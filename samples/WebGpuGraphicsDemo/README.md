# WebGpuGraphicsDemo

A tour of CodeBrix.WebGpu.Graphics: one short scene per feature, each written to be read as example code (`Scenes/`, one file per scene). It runs live in a window or headless into PNG files, and every scene shows the same HUD - drawn with the Graphics package's own text.

| Key | Scene | What it shows |
|---|---|---|
| `antialiasing` | Multisampling | the same scene at 1 sample (left) and 4 samples (right), side by side |
| `models` | Model renderer | `Tint`, `Alpha`, hidden nodes; `EndOpaque` / sky / `EndBlended` with `TwoPassDoubleSided` and `SortBlendedByCurrentPose` against the defaults |
| `culling` | Frustum culling | hundreds of props around a turning camera: the same picture, far fewer instances drawn; a map of what is outside the view |
| `picking` | Picking and the orbit controller | `ScreenToRay` + `NearestBoxHit`, labels following 3D points, `OrbitController` fed plain values from the window's events, `FrameBox` |
| `lights` | Local lights | point lights and a spotlight at dusk |
| `shadows` | Shadows | the sun's shadow from one map, in four cascades, and spotlights casting at night |
| `lod` | Level of detail | `LodInstance` levels dissolving into each other as the camera moves |
| `glow-bloom` | Glow layer and bloom | camera-facing, flat and pulsing glows; bloom at default, strong and off |
| `particles` | GPU particles | sparks (stretched), smoke (lit), a fountain |
| `timings` | Frame timer | GPU time per pass and CPU time per frame (`FrameTimer`) |
| `pond` | Water | a wave field stirred by the pointer, rain, refraction, caustics, sheen |
| `lake` | Water | open-water waves to the horizon, barrels floating on `HeightAt` / `NormalAt` |
| `river` | Water | flowing water (`Flow`) and pools shaped by masks |
| `text` | Text | atlas HUD, labels that follow 3D points, paragraphs, fit-to-box, missing characters, a text texture on a model |
| `compose-readback` | Drawing over 3D, route 1 | the frame read back and handed to a CodeBrix.Imaging.Drawing session as its background |
| `compose-skia` | Drawing over 3D, route 2 | the Skia flavour of CodeBrix.Imaging.Drawing drawing straight onto the frame's GPU texture |
| `compose-texture` | Drawing over 3D, route 3 | the Drawing animation uploaded as a texture: a sprite and the base colour of a model |

Each frame: the scene draws its 3D picture into an RGBA16Float target, bloom is added when the scene uses it, the tone mapper writes the final target (the texture of a zero-copy `WebGpuSkiaTarget`), then a second WebGPU frame draws the scene's 2D overlay and the HUD on top. Every pass is timed by the `FrameTimer`. Scenes see only the scene time and its step, and input as plain values - a scene that uses the pointer plays a script of its own until you take over.

The sample is not packed and is not part of any NuGet package.

## Running it

Live, in a window (Left / Right switch scenes, Space pauses, H hides the HUD, Escape quits; a scene's own keys are in its HUD):

```
dotnet run --project samples/WebGpuGraphicsDemo
dotnet run --project samples/WebGpuGraphicsDemo -- --scene pond
dotnet run --project samples/WebGpuGraphicsDemo -- --tour 5              # the next scene every 5 seconds
dotnet run --project samples/WebGpuGraphicsDemo -- --seconds 10          # closes by itself
dotnet run --project samples/WebGpuGraphicsDemo -- --list                # the scene keys
```

Headless, writing PNG files at a fixed time step (frame n shows scene time n / fps; nothing reads a clock, so the same command always gives the same pictures):

```
dotnet run --project samples/WebGpuGraphicsDemo -- --headless out --scene all
dotnet run --project samples/WebGpuGraphicsDemo -- --headless out --scene shadows --stills 1,4,7 --frames 48 --fps 24
```

Each scene writes `out/<scene>/still-<T>s.png` for each still time (its own when `--stills` is not given) and `out/<scene>/frames/frame-NNNN.png` (the first 24 frames; `--frames 0` for none). A headless HUD leaves the frame timer's measured numbers out, because they differ from run to run; `--timings` shows them. `--size WIDTHxHEIGHT` and `--no-hud` work in both modes.

## The Drawing flavour

The compositing scenes use the published CodeBrix.Imaging.Drawing package. Its two flavours are alternatives (never both in one application): the sample uses the Skia flavour by default, which route 2 needs; routes 1 and 3 work with either. To build with the fully managed flavour instead (route 2 is then left out):

```
dotnet run --project samples/WebGpuGraphicsDemo -p:DrawingFlavor=NoSkia -- --scene compose-readback
```

The sample uses the CodeBrix.WebGpu.Native package that the Skia and Graphics projects pin; add `-p:UseLocalNativeProject=true` to build against the Native project in this repository instead.

## Credits

The models are public-domain (CC0, Creative Commons Zero) assets by Kenney (www.kenney.nl); only the files the sample uses are included, each pack's licence beside its models in `Assets/`:

* **Cube Pets** - `Assets/cube-pets/`, licence `LICENSE-Kenney-cube-pets.txt`
* **Survival Kit** - `Assets/survival-kit/`, licence `LICENSE-Kenney-survival-kit.txt`

The font is **Roboto** (Regular and Bold) - Copyright 2011 The Roboto Project Authors - under the SIL Open Font License 1.1, in `Assets/fonts-roboto/` with its `OFL.txt`.

Thank you, Kenney, for the wonderful free assets.
