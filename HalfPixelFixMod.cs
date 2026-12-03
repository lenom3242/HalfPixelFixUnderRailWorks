using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Microsoft.Xna.Framework;
using UnderRailWorks;

namespace HalfPixelFix;

/// <summary>
/// Removes the legacy Direct3D 9 (-0.5px, -0.5px) half-pixel projection offset
/// from Underrail's custom world sprite batcher (UrGenericSpriteBatchBase).
///
/// Under XNA (D3D9), pixel centers sit at integer coordinates (x, y), so
/// UrGenericSpriteBatchBase shifts MatrixTransform by (-1/W, +1/H), i.e. -0.5px.
/// Under FNA (D3D11, OpenGL, SDL_GPU), pixel centers sit at (x + 0.5, y + 0.5) and
/// MojoShader does not add half-pixel fixup to custom shaders (LocaleOmniShader, etc.),
/// so keeping the -0.5px shift places quad top/left edges directly on adjacent pixel
/// centers and causes PointClamp texture-atlas bleeding lines.
/// </summary>
public sealed class HalfPixelFixMod : WorksMod
{
    private const string BatchBaseFullName =
        "TimelapseVertigo.Materialization.Batching.UrGenericSpriteBatchBase`2";

    private static ModLog modLog;
    private Harmony harmony;

    public override void Load()
    {
        modLog = Log;
        harmony = new Harmony(Id);

        int patchedCount = PatchSpriteBatchBase();
        if (patchedCount == 0)
        {
            Log.Warn("Could not find UrGenericSpriteBatchBase projection method to patch.");
        }
        else
        {
            Log.Info($"Patched {patchedCount} UrGenericSpriteBatchBase projection method(s).");
        }
    }

    public override void Unload()
    {
        harmony?.UnpatchAll(Id);
        harmony = null;
        modLog = null;
    }

    private int PatchSpriteBatchBase()
    {
        Assembly gameAsm = FindGameAssembly();
        if (gameAsm == null)
        {
            Log.Warn($"Could not find assembly containing {BatchBaseFullName}; skipping patch.");
            return 0;
        }

        // Harmony patches closed generic instantiations reliably; discover all subclasses
        // of UrGenericSpriteBatchBase`2 (e.g. `drl`) without relying on obfuscated names.
        var closedBases = new HashSet<Type>();
        foreach (Type t in SafeGetTypes(gameAsm))
        {
            Type baseType = t.BaseType;
            if (baseType != null &&
                baseType.IsGenericType &&
                baseType.GetGenericTypeDefinition().FullName == BatchBaseFullName)
            {
                closedBases.Add(baseType);
            }
        }

        var transpiler = new HarmonyMethod(
            typeof(HalfPixelFixMod).GetMethod(
                nameof(RemoveHalfPixelOffsetTranspiler),
                BindingFlags.Static | BindingFlags.NonPublic));

        int count = 0;
        foreach (Type closedBase in closedBases)
        {
            MethodInfo target = FindProjectionMethod(closedBase);
            if (target == null)
            {
                Log.Warn($"Projection method not found on {closedBase.FullName}.");
                continue;
            }

            harmony.Patch(target, transpiler: transpiler);
            count++;
        }

        return count;
    }

    private static Assembly FindGameAssembly()
    {
        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                if (asm.GetType(BatchBaseFullName, throwOnError: false) != null)
                    return asm;
            }
            catch
            {
                // Ignore dynamic/unreadable assemblies.
            }
        }

        return null;
    }

    private static IEnumerable<Type> SafeGetTypes(Assembly asm)
    {
        try
        {
            return asm.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(t => t != null);
        }
    }

    private static MethodInfo FindProjectionMethod(Type closedBase)
    {
        const BindingFlags flags =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        foreach (MethodInfo m in closedBase.GetMethods(flags))
        {
            if (m.ReturnType != typeof(void) || m.GetParameters().Length != 0)
                continue;

            List<CodeInstruction> instructions = PatchProcessor.GetOriginalInstructions(m);
            bool setsMatrixTransform = instructions.Any(
                ci => ci.opcode == OpCodes.Ldstr && ci.operand as string == "MatrixTransform");
            if (setsMatrixTransform)
                return m;
        }

        return null;
    }

    private static IEnumerable<CodeInstruction> RemoveHalfPixelOffsetTranspiler(
        IEnumerable<CodeInstruction> instructions)
    {
        FieldInfo fieldM41 = typeof(Matrix).GetField(nameof(Matrix.M41));
        FieldInfo fieldM42 = typeof(Matrix).GetField(nameof(Matrix.M42));

        var codes = new List<CodeInstruction>(instructions);
        int patched = 0;

        // Match the stock D3D9 half-pixel subtraction in UrGenericSpriteBatchBase`2:
        //   ldloca.s <matrix>
        //   ldflda   Matrix::M41   (or Matrix::M42)
        //   dup
        //   ldind.r4
        //   ldloc*   <invW or invH>
        //   sub
        //   stind.r4
        // Replace the loaded offset with 0f so M41 remains -1f and M42 remains 1f.
        for (int i = 0; i <= codes.Count - 6; i++)
        {
            if (codes[i].opcode != OpCodes.Ldflda)
                continue;

            var field = codes[i].operand as FieldInfo;
            if (field != fieldM41 && field != fieldM42)
                continue;

            if (codes[i + 1].opcode == OpCodes.Dup &&
                codes[i + 2].opcode == OpCodes.Ldind_R4 &&
                codes[i + 3].IsLdloc() &&
                codes[i + 4].opcode == OpCodes.Sub &&
                codes[i + 5].opcode == OpCodes.Stind_R4)
            {
                codes[i + 3].opcode = OpCodes.Ldc_R4;
                codes[i + 3].operand = 0f;
                patched++;
            }
        }

        if (patched != 2)
        {
            modLog?.Warn($"Expected 2 half-pixel subtractions (M41, M42), patched {patched}.");
        }

        return codes;
    }
}
