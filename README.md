# Half-Pixel Fix (`HalfPixelFix`)

Fixes the 1-pixel texture-atlas bleeding lines (horizontal/vertical `┌` edges around world tiles, railings, props, and sprites) that appear when running Underrail under **UnderRailWorks / FNA** (`d3d11`, `opengl`, and `sdlgpu` backends).

---

## Root Cause (for the UnderRailWorks developer)

1. Underrail’s UI uses `Microsoft.Xna.Framework.Graphics.SpriteBatch` (via `bc2`), where FNA’s `SpriteBatch.PrepRenderState()` already builds `MatrixTransform` **without** a D3D9 half-pixel offset (`M41 = -1`, `M42 = +1` for identity).
2. However, Underrail’s world renderer (`a7m::vo` / `mv::iu` → `drl`) uses the game’s own custom batcher, **`TimelapseVertigo.Materialization.Batching.UrGenericSpriteBatchBase<TVertex, TRenderParameters>`**, paired with `SamplerState.PointClamp` and custom XNB shaders (`Shaders\LocaleOmniShader`, `LocaleNightvisionShader`, `LocaleNightvisionAdvancedShader`, `ElectronicCameraShader`).
3. Those shaders transform vertex positions directly by `MatrixTransform` (`oPos = mul(v0, MatrixTransform)`) and MojoShader does **not** inject a half-pixel fixup for D3D11/OpenGL/SDL_GPU.
4. `UrGenericSpriteBatchBase<,>`’s projection setup method (`drl`’s base method `b()`) still hardcodes the legacy Direct3D 9 `-0.5` pixel offset:

```csharp
float invW = viewport.Width  > 0 ?  1f / viewport.Width  : 0f;
float invH = viewport.Height > 0 ? -1f / viewport.Height : 0f;

Matrix m = default;
m.M11 = invW * 2f;
m.M22 = invH * 2f;
m.M33 = 1f;
m.M44 = 1f;
m.M41 = -1f - invW; // -0.5 px in X (D3D9 only)
m.M42 =  1f - invH; // -0.5 px in Y (D3D9 only)
```

5. Under FNA’s backends (D3D11, OpenGL, SDL_GPU), pixel centers are at `(x + 0.5, y + 0.5)` instead of D3D9’s `(x, y)`. Keeping the `-0.5` pixel shift places each quad’s **top** and **left** edges directly onto the adjacent pixel centers `(dx - 1) + 0.5` and `(dy - 1) + 0.5`, which are included by the top-left rasterization rule and sample texel `sx - 1` / `sy - 1` from neighboring sprites in the texture atlas.

### Recommended Upstream Fix in `UnderRailWorks`

`UnderRailWorks` already transpiles `UrGenericSpriteBatchBase<,>`’s projection method in `EngineFixHooks.Projection` (wrapping `Matrix` with `UiScaleFix.Transform`). Removing the `- invW` / `- invH` subtraction on `M41` and `M42` (or removing `-0.5px` inside `EngineFixHooks`) fixes the root cause across all FNA3D backends and works cleanly with `UiScaleFix`.

---

## Building the Mod

```sh
dotnet build
```

This builds `HalfPixelFix.dll` and deploys it to `<UnderRailPath>/Mods/HalfPixelFix/`.
To package a release zip:

```sh
dotnet build -t:PackMod
```
