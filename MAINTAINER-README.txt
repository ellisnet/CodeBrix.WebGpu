================================================================================
MAINTAINER-README: CodeBrix.WebGpu
Notes for people and agents MAINTAINING this repository - not for package
consumers
================================================================================

If you are CONSUMING the NuGet package, stop reading and open AGENT-README.txt
instead. Everything below is about the repository itself: how it is laid out,
how the binding is generated, how the natives are built and bumped, how it is
tested and packaged, and the conventions the source follows.


PURPOSE AND SCOPE
=================

  PackageId:        CodeBrix.WebGpu.Native.MitLicenseForever
  Assembly:         CodeBrix.WebGpu.Native (root namespace the same)
  Project:          src/CodeBrix.WebGpu.Native/CodeBrix.WebGpu.Native.csproj
  License:          MIT (repository LICENSE); natives: LICENSE-WgpuNative.txt
  Consumer doc:     AGENT-README.txt

  PackageId:        CodeBrix.WebGpu.Skia.MitLicenseForever
  Assembly:         CodeBrix.WebGpu.Skia (root namespace the same)
  Project:          src/CodeBrix.WebGpu.Skia/CodeBrix.WebGpu.Skia.csproj
  License:          MIT (repository LICENSE)
  Consumer doc:     src/CodeBrix.WebGpu.Skia/AGENT-README.txt (+ its own README.md)
  Design notes:     THE SKIA PACKAGE, below

  PackageId:        CodeBrix.WebGpu.Graphics.MitLicenseForever
  Assembly:         CodeBrix.WebGpu.Graphics (root namespace the same)
  Project:          src/CodeBrix.WebGpu.Graphics/CodeBrix.WebGpu.Graphics.csproj
  License:          MIT (repository LICENSE)
  Dependencies:     CodeBrix.WebGpu.Native, CodeBrix.Imaging.ApacheLicenseForever
                    (Apache-2.0; image decoding/encoding) and
                    CodeBrix.Graphics3D.Gltf2.MitLicenseForever (glTF reading),
                    both pinned in the csproj; nothing else, ever
  Consumer doc:     src/CodeBrix.WebGpu.Graphics/AGENT-README.txt (+ its own README.md)
  Design notes:     THE GRAPHICS PACKAGE, below

The repository produces THREE packages, all MIT, from one solution
(CodeBrix.WebGpu.slnx):

  CodeBrix.WebGpu.Native     the natives + the thin generated binding (built)
  CodeBrix.WebGpu.Skia       wgpu <-> SkiaSharp: zero-copy into a GPU SKSurface
                             (Vulkan / Metal / Direct3D 12), GPU copy or
                             readback otherwise (built - phase 2)
  CodeBrix.WebGpu.Graphics   the high-level graphics API over the binding:
                             context, resources, pipelines, 2D sprite batch,
                             lit 3D meshes, images + animated textures, glTF
                             models (PBR, GPU skinning + morphs, animation
                             playback), image-based lighting, skybox, tone
                             mapping, headless + window presentation with
                             optional 4x multisampling
                             (built - phase 3, extended 2026-10-13)

The upstream pin is stated as "wgpu 29.0.3 via wgpu-native v29.0.1.1" (the
wgpu-native RELEASE, not trunk). Its webgpu-headers submodule commit is
673658bc2bd70ec39fc55ebe6bb0173cf6d0a603.


REPOSITORY LAYOUT
=================

  CodeBrix.WebGpu.slnx       the one solution. Solution Items = the canonical
                             ten files (.gitignore, AGENT-README.txt,
                             EXTRAS-README.txt, global.json,
                             icon-codebrix-128.png, LICENSE,
                             MAINTAINER-README.txt, README-INDEX.txt, README.md,
                             THIRD-PARTY-NOTICES.txt); folders Tests, Tools,
                             Samples (WebGpuGraphicsDemo, WebGpuModelViewer,
                             WebGpuModelViewer.Android). samples/
                             VenusMusicVideo is not in the solution (it
                             downloads its planet data on the first run and
                             needs ffmpeg): build it by its csproj.
  global.json                selects the Microsoft.Testing.Platform test runner;
                             pins no SDK.
  src/CodeBrix.WebGpu.Native/
      Generated/*.g.cs       GENERATED - never edit (see THE BINDING GENERATOR)
      include/               GENERATED codebrix_wgpu_procs.h / .rs (native
                             modules; packed as include/ with webgpu.h, wgpu.h,
                             codebrix_wgpu.h and LICENSE-WgpuNative.txt taken
                             from wgpu-native-tools/)
      Sharing/               IWebGpuDeviceSource, IWebGpuTextureTarget
      Modules/               hand-written halves of CodebrixDeviceHandoff /
                             CodebrixFrameHandoff (Fill / From / BeginWebGpuPass)
      CodeBrixWebGpuNative.cs, WebGpu.cs, WgpuString.cs, WgpuException.cs,
      StructLayoutInfo.cs, Interop/WgpuLibrary.cs (resolver),
      Interop/RuntimeMarshalling.cs ([assembly: DisableRuntimeMarshalling])
      runtimes/<rid>/native/ the committed natives + LICENSE-WgpuNative.txt
                             (adopted from wgpu-native-tools/output/ by agent /
                             maintainer after the gate; not built by MSBuild)
  src/CodeBrix.WebGpu.Skia/
      Devices/               WebGpuSkiaDevice (owned + adopted routes), options,
                             backend / route enums
      Targets/               WebGpuSkiaTarget (tiers, frame protocol, readback),
                             options, tier enum, WebGpuSkiaSurfaceBacking
      Backends/              internal SkiaBridge per backend: GRContext on the
                             wgpu device, GRBackendTexture over a wgpu texture,
                             native texture -> wgpu texture
      Interop/               internal: adapter/device/map requests, Vulkan
                             entry-point lookup, constants, pixel formats
      README.md, AGENT-README.txt   THIS package's docs (packed with
                             None Update, the CodeBrix.RustTools.Docker pattern)
  src/CodeBrix.WebGpu.Graphics/
      Context/               GraphicsContext (partial: core, resources,
                             pipelines, meshes, presentation factories),
                             options, backend enum, GraphicsResource base,
                             GraphicsError, GraphicsException +
                             ShaderCompilationException
      Resources/             GpuBuffer, GpuTexture, GpuSampler (+ description),
                             GpuShader, bind-group layouts / groups and their
                             entry structs, TextureFormats
      Pipelines/             VertexLayout (+ builder, VertexElementAttribute,
                             VertexFormats), render / compute builders and
                             pipelines, blend / depth / cull presets
      Frames/                GraphicsFrame, RenderPass, ComputePass
      Presentation/          RenderTargetView, TargetFormats,
                             Multisampling, HeadlessRenderTarget,
                             NativeWindowSource, WindowSurface
      Drawing2D/             SpriteBatch (+ internal SpriteVertex)
      Drawing3D/             Mesh, MeshVertex, MeshData, MeshShapes, Camera +
                             OrbitCamera + ScreenPoint, Ray, OrbitController
                             (+ OrbitLimits, OrbitDragMode), SceneLighting,
                             LitMaterial, MeshRenderer (+ internal
                             InstanceData)
      Visibility/            CullVolume (the view volume and its box test)
      Common/                Color4
      Images/                image files -> textures (CodeBrix.Imaging), GPU
                             mipmap generator, AnimatedTexture, readback/save
      Models/                glTF loading (GltfModelLoader over Gltf2), Model,
                             ModelInstance, ModelPoseEdit, ModelRenderer + the
                             internal PBR render path, draw plan and culling
                             bounds (ModelBounds), SunShadowMap, the internal
                             shadow maps and depth pipelines (ModelShadows),
                             LodInstance / LodLevel / LodState (level of
                             detail) and the internal LodDither
      Animation/             AnimationPlayer, AnimationState, the allocation-
                             free channel sampler
      Lighting/              EnvironmentMap + baker and shaders, procedural
                             sky, RadianceHdrDecoder, FloatImage,
                             SkyboxRenderer, ToneMapper, LocalLight /
                             PointLight / SpotLight (+ internal
                             LocalLightShading: curves and selection),
                             ShadowSettings (ShadowMapSize, SunShadowSettings,
                             SpotShadowSettings) and internal Shadows (light
                             views, cascades, spot selection)
      Queries/               GpuQuerySet, GpuTimer, FrameTimer (+ options,
                             timings; internal RollingMean)
      Effects/               BloomRenderer, GlowLayer (+ Glow, GlowPulse,
                             GlowFacing, GlowNearFade, GlowBlend),
                             ParticleSystem (+ emitter, settings, shapes,
                             stretch, options), the factories, and the
                             internal GlowDrawing (shared by glows and
                             particles) and ParticleMath
      Water/                 WaveField (+ options, edge, drop, wake, stir,
                             rain, WaveMask), CpuWaveField, OpenWaterWaves
                             (+ GerstnerWave, GerstnerWaveRecord),
                             WaterRenderer (+ WaterFrame, WaterRenderStats),
                             WaterSurface (+ WaterField), WaterLook (+
                             caustics, detail, sheen), WaterMask /
                             WaterCoverage, the factories, and the internal
                             CPU twins (namespace .Water: WaveMath, WaveCore,
                             WaveRainMath, GerstnerMath, WaterMath with the
                             uniform record) and SceneCapture
      Text/                  the text facility, namespace
                             CodeBrix.WebGpu.Graphics.Text (a port of the
                             WebPlatform core crate's text module): Font (+
                             shaping, paragraphs; fonts from bytes over
                             CodeBrix.Imaging's font stack), GlyphRasterizer,
                             GlyphAtlas (+ layout, GPU upload), paragraph and
                             quad records, TextTexture, and the internals
                             SfntReader (collection faces, the character map),
                             CoverageFiller and OutlineFlattener (copied from
                             CodeBrix.Imaging.Drawing.NoSkia), ShelfPacker,
                             OutlineRecorder, TextCharacters;
                             GraphicsContext.Text (CreateTextTexture) lives
                             here too
      Bundles/               RenderBundleBuilder, GpuRenderBundle
      Diagnostics/           GraphicsDiagnostics (engine build info, logging,
                             reports)
      Sharing/               Wrap(IWebGpuDeviceSource), BeginFrame /
                             WrapTexture over IWebGpuTextureTarget, native
                             device interop (Vulkan / D3D12 / Metal, adoption)
      Shaders/               internal WGSL: BuiltInShaders (sprite batch, lit
                             mesh), PbrBodyShader (model renderer; copied
                             from the WebPlatform graphics crate) and its
                             PbrFeatures flags, ShadowDepthShader (the model
                             renderer's shadow passes), EffectShaders (bloom,
                             glow layer, particles) and WaterShaders (the
                             wave field, the water surface, the scene
                             capture); see SHADER TEXT FROM THE RUST CRATE
      Interop/               internal: adapter / device / map / error-scope
                             requests, task-returning waits, callback
                             registry, UTF-8 scratch memory
      README.md, AGENT-README.txt   THIS package's docs (None Update)
  samples/WebGpuGraphicsDemo/ the feature tour (not packed; Samples solution
                             folder) - Hosting/, Rendering/, Hud/, Scenes/
                             (one file per scene; Compositing/ the Drawing
                             routes), Assets/ (CC0 models, Roboto + OFL.txt)
  samples/WebGpuModelViewer/  the model-viewer sample (not packed; Samples
                             solution folder) - Scene/, Hud/, Rendering/,
                             Hosting/, Assets/ (CC0 models + licence files)
  samples/WebGpuModelViewer.Android/  the same sample on Android (links the
                             desktop sources and assets; needs the android
                             workload to build the solution)
  tests/CodeBrix.WebGpu.Graphics.Tests/        the Graphics package on a real GPU
  tests/CodeBrix.WebGpu.Native.Tests/          the binding against a real native
  tests/CodeBrix.WebGpu.Skia.Tests/            the Skia package on a real GPU
  tests/CodeBrix.WebGpu.BindingGenerator.Tests/ the generator (+ Fixtures/,
                             Golden/*.golden, the header-parity test)
  tools/CodeBrix.WebGpu.BindingGenerator/      the generator (never packed)
      Templates/*.scriban    the Scriban templates (embedded resources)
  wgpu-native-tools/         everything native - see wgpu-native-tools/README.txt
      wgpu-native/           vendored, unmodified wgpu-native release
      wgpu-native/ffi/webgpu-headers/  vendored, unmodified webgpu-headers
      wgpu-hal/              vendored, unmodified wgpu-hal crate, which patches change
      naga/                  vendored, unmodified naga crate, which patches change
      naga-tests/            what the patched naga makes of WGSL, on every back
                             end: text and errors, no GPU (naga-tests/run.sh)
      vendor/                every other Rust crate the build compiles, unmodified
      specs/wgpu.yml         hand-maintained transcription of wgpu.h (below)
      specs/codebrix.yml     the CodeBrix extras contract
      specs/expected-exports.txt  GENERATED export list (the symbol gate)
      specs/proc-table-notes.txt  hand-written per-function notes rendered into
                             the native-module function table (UNSUPPORTED: ...)
      codebrix-wgpu/         our Rust crate (the cdylib), patches/, licenses/,
      linux/ android/ windows/ macos/ build scripts, build-host.sh,
      refresh-upstream.sh, output/ unstripped/ (build products)


BUILDING
========

    dotnet build -c Release CodeBrix.WebGpu.slnx

0 warnings / 0 errors is the bar. GenerateDocumentationFile is on for the
library and the generator: CS1591 is fixed by writing the doc comment (for
generated members: by fixing the YAML doc or the fallback in the renderer),
never with NoWarn. The library needs AllowUnsafeBlocks; nothing else is
special. Building does NOT run the generator - Generated/ is committed.

Skia and Graphics consume the PUBLISHED Native package by default (pinned in
their csprojs). Until that pin exists on nuget.org, and whenever a Native
change is to be built and tested together with Skia/Graphics, add
-p:UseLocalNativeProject=true to every build, test and run command (it swaps
in a ProjectReference to src/CodeBrix.WebGpu.Native; see PACKAGING /
PUBLISHING, HOW SKIA AND GRAPHICS REFERENCE NATIVE):

    dotnet build -c Release CodeBrix.WebGpu.slnx -p:UseLocalNativeProject=true


TESTING
=======

xUnit v3 + SilverAssertions. The runner is Microsoft.Testing.Platform,
selected by global.json (do not delete it - without it `dotnet test` falls
back to the VSTest bridge, which fails on the .NET 10 SDK). No coverage
collector is referenced.

    dotnet test --solution CodeBrix.WebGpu.slnx -c Debug
    dotnet test --solution CodeBrix.WebGpu.slnx -c Release

If the SDK reports zero tests, run the test assemblies directly and quote
their counts:

    dotnet tests/CodeBrix.WebGpu.BindingGenerator.Tests/bin/Debug/net10.0/CodeBrix.WebGpu.BindingGenerator.Tests.dll
    dotnet tests/CodeBrix.WebGpu.Native.Tests/bin/Debug/net10.0/CodeBrix.WebGpu.Native.Tests.dll
    dotnet tests/CodeBrix.WebGpu.Skia.Tests/bin/Debug/net10.0/CodeBrix.WebGpu.Skia.Tests.dll
    dotnet tests/CodeBrix.WebGpu.Graphics.Tests/bin/Debug/net10.0/CodeBrix.WebGpu.Graphics.Tests.dll

Which native the tests load: Native.Tests (always a ProjectReference to
Native's source) copies the committed src/CodeBrix.WebGpu.Native/runtimes/**
into its output (exactly what the package ships). The Skia and Graphics test
projects and the samples carry the same copy (the Android sample as
AndroidNativeLibrary items), but a target in each drops it again when the
Native PACKAGE is among the resolved package assets (default mode): then the
package's natives are the only ones copied. In local mode
(-p:UseLocalNativeProject=true) they use the committed copy. To test a native
you have just built on this box, run wgpu-native-tools/build-host.sh and adopt
its output into runtimes/linux-x64/native/ first (see
wgpu-native-tools/README.txt), and run the Skia/Graphics tests in local mode.

The GPU tests need a WebGPU adapter. Every one of them SKIPS (with the reason)
when none is found - a skip is not a pass. The development laptop has Intel
UHD Vulkan + llvmpipe; do not install software rasterisers to make tests pass.
The fixture (GpuSession.PlatformBackend) requests Vulkan, or Metal on macOS,
where the natives compile only Metal (Jeremy's Apple Silicon Mac runs the GPU
round trips that way); the codebrix Vulkan-extras tests stay Linux-only.

The Native tests include the guards that tie the repository together:
  * GeneratedFilesDriftTests: Generated/*.g.cs and specs/expected-exports.txt are
    exactly what the generator produces from the committed inputs; every
    LibraryImport entry point is in expected-exports.txt and vice versa.
  * CodeBrixWebGpuNativeTests.CheckStructLayouts_*: size + alignment of EVERY
    generated struct equals what the native reports
    (wgpuCodebrixGetStructLayout) - the safety net of a generated binding.
  * PackageContentTests: the newest nupkg of the configuration has the assembly,
    the documents and exactly the committed runtimes/ files; include/ holds
    exactly the six native-module files, byte-identical to their sources; and
    (no package needed) every committed Linux/Android .so has the ELF SONAME
    libcodebrix_wgpu.so and both macOS dylibs the install name
    @rpath/libcodebrix_wgpu.dylib (tests/.../NativeBinaryReader.cs) - the
    identities the dynamic loaders reuse for directly linked native modules.
    A native rebuild that drops them fails here.
The generator tests include HeaderParityTests (see THE SPECIFICATIONS).
A test of a call that ends the process on an unpatched engine starts with
EngineProbe.RequirePatch("<number>"): with a native that lacks the patch it
fails with that message, instead of ending the test run.

`dotnet test --solution` also starts the Android sample's project; with more
than one Android device attached it refuses to run and nothing is tested. Run
the four test projects (dotnet test --project ...) or their assemblies then.

The Skia tests (tests/CodeBrix.WebGpu.Skia.Tests) copy the same committed
natives into their output and add SkiaSharp.NativeAssets.Linux (test-only).
Their fixture (SkiaGpuFixture) uses WebGpuSkiaDevice.Create() - Vulkan on
Linux, Direct3D 12 on Windows, Metal on macOS - and every GPU test skips with
the reason when there is no adapter or no GRContext. Platform-specific tests
skip elsewhere: AdoptMetal on non-macOS, the Windows backend-order and
Vulkan-on-Windows tests on non-Windows, AdoptVulkan where the platform has no
Vulkan. TimingTests prints frames per second per tier (test output and
bin/<config>/net10.0/skia-tier-timing.txt) and asserts only sanity.
PackageContentTests checks the Skia nupkg of the same build (documents, no
runtimes/, dependencies = SkiaSharp + CodeBrix.WebGpu.Native.MitLicenseForever
at exactly the pinned version); it skips in local mode, which packs nothing.

The Graphics tests (tests/CodeBrix.WebGpu.Graphics.Tests) copy the same
committed natives; their fixture (GraphicsGpuFixture) uses
GraphicsContext.TryCreate() on the platform default backend and every GPU test
skips with the reason when there is none. Pure tests (vertex layouts, camera
maths, generated shapes, colours, native window descriptions) need no GPU.
Pixel tests render to headless targets and assert colours at known
coordinates (sprite batch, lit cube, instancing, depth order, culling,
translucency). SkiaSharingTests reference the Skia project and
SkiaSharp.NativeAssets.Linux (test-only; the Graphics package references
neither): a GraphicsContext wraps a WebGpuSkiaDevice's device and renders into
a WebGpuSkiaTarget through the frame protocol. PackageContentTests checks the
Graphics nupkg of the same build (documents, no runtimes/, dependencies = exactly
CodeBrix.WebGpu.Native.MitLicenseForever, CodeBrix.Imaging.ApacheLicenseForever
and CodeBrix.Graphics3D.Gltf2.MitLicenseForever at their pinned versions); it
skips in local mode, which packs nothing.
ImageTextureTests / AnimatedTextureTests generate their images in-test with
CodeBrix.Imaging; ModelLoadingTests load the CC0 models in
tests/CodeBrix.WebGpu.Graphics.Tests/Assets (credited in THIRD-PARTY-NOTICES.txt,
copied to the output by the test csproj) and build further glTF documents
in-test. ModelCorpusTests is OPT-IN: set CODEBRIX_WEBGPU_MODEL_CORPUS to one
or more folders (path-list separated, e.g. the Kenney "3D assets" folder and
a Poly Haven download) and optionally CODEBRIX_WEBGPU_MODEL_CORPUS_REPORT to a
file for the per-pack timing summary; it is skipped otherwise.
ModelPbrTests compare the model renderer with a CPU reference of the glTF BRDF
(lit spheres) and with known answers (emissive, unlit, mask, sorted blending,
normal-map orientation for file / generated / derivative tangents, texture
transforms, double-sided faces, lights, ambient, exposure, sRGB vs UNORM
targets, the environment hook, pipeline caching); ModelSkinningTests pose the
committed archer (bind pose = unskinned draw, a joint pose against CPU
skinning, a root rotation against the same world rotation); ModelMorphTests
use an in-test morph quad. AnimationSamplingTests check channel evaluation
(STEP, LINEAR, CUBICSPLINE, quaternion edge cases, the key cursor) without a
GPU; AnimationPlayerTests play clips of an in-test glTF (loop / once /
ping-pong, cross-fades, layers, hemisphere-corrected blends, morph weights,
pose edits) and the archer (zero allocation per update);
ModelAnimationRenderTests render the animated indicator and archer against
the same poses set by hand; ModelMirroringTests cover mirroring node and
instance transforms. ModelDrawPlanTests and PbrDataTests are host tests
ported from the Rust crate (the draw plan: runs, mirrored / faded / hidden /
dithered instances, the rest-pose and current-pose sorts, two-pass pairs,
shadow-pass draws; the frame-uniform, instance and material layouts against
the WGSL); MaterialTextureOverridesTests and ModelRenderStatsTests port the
override bookkeeping and the frame figures; ModelRendererTests,
ModelInstanceTests and ModelTests draw instance looks, hidden nodes, the
EndOpaque / skybox / EndBlended order, the two WebPlatform options, texture
transforms and overrides, material changes before the first draw, and all of
it at 4 samples (plus an opt-in render for viewing, under
CODEBRIX_WEBGPU_RENDER_OUTPUT). CullVolumeTests, ModelBoundsTests (made-up
models that turn, bend and morph far, checked against an independent poser,
and every committed test model read back from the GPU), RayTests,
OrbitControllerTests and LocalLightTests port the Rust host tests of culling,
grown bounds, picking, the orbit controller and local lights;
FrustumCullingTests, LocalLightRenderingTests and PickingAndFramingTests
check them on the GPU (culled instances leave the picture byte-identical,
NeverCull, grown bounds of an animated model; a point light's reach, a spot's
cone, the sixteen most important lights, byte-identical output without local
lights; a picked pixel's instance, FrameBox; at 1 and 4 samples), plus an
opt-in render of lights, framing and picking under
CODEBRIX_WEBGPU_RENDER_OUTPUT.
ZERO-ALLOCATION TESTS ("allocates nothing once warm") follow one rule, kept
in tests/.../ZeroAllocation.cs: warm the operation up, measure it several
times independently (ZeroAllocation.Measurements windows) and assert that the
SMALLEST figure is zero. GC.GetAllocatedBytesForCurrentThread now and then
jumps by the unused rest of the thread's allocation quantum (just under 8 KB)
with no allocation in our code, mostly while the machine is busy; such a jump
hits one window, not all of them. A real per-call allocation shows in every
window, so the minimum proves as much as one measurement did. These tests
also stay in RunAloneCollection (no parallel classes beside them, and away
from GraphicsDiagnosticsTests, which installs a process-wide log callback
that allocates on every thread's WebGPU calls). A new zero-allocation test
uses ZeroAllocation and joins that collection.
TEXT TESTS: FontTests, GlyphRasterizerTests, ShelfPackerTests,
GlyphAtlasTests and ParagraphTests port the Rust core crate's text host tests
(tests.rs, tests_atlas.rs, tests_paragraph.rs) with the same two fonts and
their font-determined numbers (Roboto's 2553 for a kerned "AV" at 2048 px,
its metrics, the ligature clusters, ...), text indices converted to UTF-16;
TextDrawingTests draw atlas text through the sprite batch and compare every
pixel with the atlas coverage (1 and 4 samples, both RGBA forms), check
growth, the upload refusals, missing characters and text textures;
TextGalleryTests is the opt-in viewing render. The fonts are Roboto Regular
and Open Sans Regular, copied byte for byte with their OFL.txt from the
CodeBrix.Platform.Fonts.Roboto and .OpenSans repositories into
tests/CodeBrix.WebGpu.Graphics.Tests/Assets/fonts-roboto and fonts-open-sans
(Roboto's OFL.txt stored with LF line endings, as the repository stores every
text file; its words unchanged). They are test assets only: the test project
is not packable, and the Graphics package packs only its documents and
library files (PackageContentTests checks that every expected file is there,
that nothing else is - beyond NuGet's own package metadata - and, separately,
that it holds no runtimes/ folder and no font or OFL file).
WaveMathTests, WaveMaskTests, OpenWaterWavesTests, WaterMathTests,
WaterSurfaceTests, WaterCoverageTests and WaterRendererTests port the Rust
water host tests (the wave equation's step, energy, damping, ring speed,
edges, masks, the clock, drops, wakes, rain and stirring; the Gerstner waves;
the surface shader's CPU twins, the mask, the flow, the cascades and the
2,544-byte uniform record against the WGSL); WaveFieldTests run the field on
the GPU against CpuWaveField (each edge mode, a mask, the clock rules,
stirring through a picking ray) and WaterRenderingTests draw the surface
(refraction, depth tint, the sun's shadow on caustics, a local light, a
mask, a flow, a wave field, the refusals, 1 and 4 samples, nothing changed
when it is not drawn); SceneCaptureTests check the capture against targets
made and disposed frame after frame (a disposed target's freed view handle is
never mistaken for a new one's); WaterGalleryTests is an opt-in viewing render
(CODEBRIX_WEBGPU_RENDER_OUTPUT) plus an opt-in stress of the pond sequence
with fresh targets every frame (CODEBRIX_WEBGPU_WATER_STRESS = rounds of 24
frames; CODEBRIX_WEBGPU_WATER_STRESS_LOG = a file for one line per frame).
RadianceHdrDecoderTests decode in-test .hdr bytes (flat,
old-style and new-style RLE, orientation, header errors) and the committed CC0
small_cathedral_1k.hdr; EnvironmentMapTests read the baked cubes back as half
floats (constant environments, a bright direction per face, irradiance of a
half-bright sky vs (1 + n.y) / 2, prefiltered mip 0 = radiance, mean kept per
mip, the BRDF LUT vs a double-precision CPU integration, the procedural sky's
shape and sun units, panorama sources); ModelEnvironmentTests run white
furnaces (dielectric and metal, three roughnesses: every pixel = the furnace
value), mirror-sphere reflections, rotation, intensity, clear coat, the
default sky, the bind-group cache and the HDR path vs the direct path;
SkyboxRendererTests and ToneMapperTests check the background and the
tone-map operators (CPU known values, GPU = CPU; preserve alpha over a
checkerboard, viewport insets, the uniform record on the CPU).
LodInstanceTests, LodDitherTests, FrameTimerTests, BloomRendererTests,
GlowDrawingTests, GlowLayerTests, ParticleMathTests and ParticleSystemTests
port the Rust host tests of those files; LodRenderingTests check a
cross-fade covers every pixel exactly once (1 and 4 samples) and that a
fading level's shadow thins out; the GPU parts of the effect tests read
RGBA16Float targets back as halves. EffectsGalleryTests is an opt-in viewing
render (CODEBRIX_WEBGPU_RENDER_OUTPUT), like the other galleries.
EffectShadersTests, WaterShadersTests, ShadowDepthShaderTests and
PbrBodyShaderTests compile every shader copied from the WebPlatform graphics
crate on the shipped engine (all PbrBodyShader variants, all sixteen shadow
variants as depth-only pipelines) and build pipelines for their entry points.
ShadowsTests and ModelShadowsTests port the Rust host tests of the shadows
(light views and volumes, spot selection, cascade splits / reach / slice
spheres / fit / whole-texel snapping, the cascade pick against the WGSL, the
map handed on); PbrDataTests cover the shadow rows of the frame.
ShadowRenderingTests draw shadows on the GPU (a caster darkens the ground and
not with shadows off, ReceivesShadows / CastsShadows, blended and faded
instances never cast, an alpha-tested cut-out, skinned and morphed poses,
cascades near and far, a spotlight, culling against the light's volume, two
pairs in one frame, 1 and 4 samples, a frame on a borrowed encoder,
SunShadowMap, byte-identical output without shadows) plus an opt-in render
for viewing; SkiaSharingTests draws them into a zero-copy WebGpuSkiaTarget's
frame; RenderPassTests cover depth-only passes into a layer of a depth array.
MultisamplingTests check the sample-count rules, the buffer plans, the target
formats and the pipeline/target check on the CPU; MultisampledRenderingTests
draw into 4-sample targets (smoothed edges where 1 sample has none, every
built-in renderer, switching counts, the SetPipeline refusal);
SkiaSharingTests also resolve multisampled frames into zero-copy, GPU-copy
and headless WebGpuSkiaTargets. PresetsTests check every blend preset's
equation on the CPU and the premultiplied ones on the GPU. Tests that assert direct
lighting set Ambient = AmbientLighting.Hemisphere (the default is the
image-based default sky). Opt-in, skipped otherwise: CODEBRIX_WEBGPU_POLYHAVEN
(a Poly Haven download folder, read in place) runs the cannon_01 morph test;
CODEBRIX_WEBGPU_RENDER_OUTPUT (a folder) receives PNG renders of the test
models (plus a few Poly Haven models when CODEBRIX_WEBGPU_POLYHAVEN is set)
and four-frame animation strips (and, from MultisampledRenderingTests, one
scene at 1 and at 4 samples with 4x crops, and a preserved-alpha tone map
over a checkerboard); CODEBRIX_WEBGPU_MODEL_TIMING (a file)
receives per-frame costs for many instances; CODEBRIX_WEBGPU_ANIMATION_TIMING
(a file) receives animation update costs for many instances. With
CODEBRIX_WEBGPU_RENDER_OUTPUT set, EnvironmentGalleryTests also render the
models and a metal / roughness sphere grid under small_cathedral (skybox, HDR
path) and under the procedural sky; CODEBRIX_WEBGPU_ENVIRONMENT_TIMING (a file)
receives environment build times (LUT, decode, bakes at several cube sizes)
and per-frame costs with and without an environment.


THE BINDING GENERATOR
=====================

    dotnet run --project tools/CodeBrix.WebGpu.BindingGenerator -- --check
    dotnet run --project tools/CodeBrix.WebGpu.BindingGenerator -- --write
        [--repo <repository root>]   (default: the folder holding the .slnx)

--check regenerates in memory and exits 1 (printing the first differing lines
of each file) when a committed output differs or is missing, when a stale
*.cs sits in Generated/ (or a stale file in src/CodeBrix.WebGpu.Native/
include/), or when the HAND-WRITTEN wgpu-native-tools/codebrix-wgpu/include/
codebrix_wgpu.h disagrees with specs/codebrix.yml ("HAND-WRITTEN ...": the
API-version define, every enum entry + value, every struct member declaration,
every WGPU_EXPORT declaration and WGPUProc typedef, rendered from the model in
webgpu.h's style and compared ignoring whitespace and WGPU_NULLABLE; nothing
extra may be declared). That header ships to native-module authors, so fix it
by hand (it is also an input of the native build) - the generator never
writes it. --write writes only the files whose bytes changed.
Exit 2 = invalid input (the message names the file and the YAML path of the
offending node). Dependencies: CodeBrix.YamlParse + CodeBrix.Templating only.

INPUTS, in merge order (the core spec must be first, as in the Go generator):
    wgpu-native-tools/wgpu-native/ffi/webgpu-headers/webgpu.yml
    wgpu-native-tools/specs/wgpu.yml
    wgpu-native-tools/specs/codebrix.yml
  validated first against wgpu-native-tools/wgpu-native/ffi/webgpu-headers/
  schema.json by a small JSON-Schema validator over YamlParse's node model
  (YAML 1.2 core typing: a quoted '0x0003' is a STRING and fails an integer
  property - write numbers unquoted).
  Plus wgpu-native-tools/specs/proc-table-notes.txt (one '<C symbol or
  pattern> <note>' per line, '*' wildcard, '#' comments; every entry must
  match an exported function or the generator refuses it - exit 2). Keep it
  in step with the LIMITS section of AGENT-README.txt.

OUTPUTS (all start with a banner: tool name, sha256 of schema.json, of each
YAML and of proc-table-notes.txt, "DO NOT EDIT"; LF line endings;
byte-deterministic):
    src/CodeBrix.WebGpu.Native/Generated/Enums.g.cs, Bitflags.g.cs,
      Structs.g.cs, Callbacks.g.cs, Functions.g.cs, Handles.g.cs,
      Constants.g.cs, StructLayouts.g.cs, ModuleInterop.g.cs
    src/CodeBrix.WebGpu.Native/include/codebrix_wgpu_procs.h
    src/CodeBrix.WebGpu.Native/include/codebrix_wgpu_procs.rs
    wgpu-native-tools/specs/expected-exports.txt  ('#' lines are comments)

THE NATIVE-MODULE OUTPUTS (Rendering/ModuleRenderer.cs, from ONE model -
Model/ModuleInterop.cs - so the three cannot drift):
  * The function table: one entry per exported function in ordinal order of
    the C symbol (= expected-exports.txt order), after a 24-byte header {u32
    size, apiVersion, functionCount, reserved; u64 signatureHash}.
    signatureHash = FNV-1a 64 of "ret wgpuName(type, type)" (C types, one
    line each, '\n'-terminated) in table order. Rendered as the C# struct
    CodebrixProcTable (delegate* unmanaged[Cdecl] fields named like the
    WebGpu methods, EntryCount / ExpectedSignatureHash / HeaderSize / Symbols),
    the C typedef WGPUCodebrixProcTable (function-pointer members, camelCase =
    the symbol without "wgpu") and the Rust #[repr(C)] struct (Option<unsafe
    extern "C" fn(..)> members, same names). Notes from proc-table-notes.txt
    become comments on each entry.
  * The hand-off structs WGPUCodebrixDeviceHandoff / WGPUCodebrixFrameHandoff
    (field lists in Model/ModuleInterop.cs; C# halves generated as partial
    structs, Fill helpers hand-written in src/.../Modules/). A field change
    bumps the struct's VERSION constant in ModuleInterop.cs.
  * C types come from TypeRef (Model/ApiModel.cs), set beside every C# type
    in ApiModelBuilder (the gen.go CType rules: T const * / T *, WGPUBool,
    size_t, arrays as count + T const *). Layouts for the asserts come from
    Model/LayoutCalculator.cs (64-bit natural alignment).
  * Checks: the C header carries _Static_assert size/offset checks (any
    compiler that includes it verifies them); the Rust file asserts size +
    alignment of EVERY struct and the table/hand-off offsets
    (cfg(target_pointer_width = "64")). Tests: ModuleInteropTests (order,
    hash, notes, renderings; the rendered C declarations equal webgpu.h's and
    wgpu.h's), CodebrixHeaderCheckTests, and in the Native tests
    CodebrixProcTableTests (every entry == NativeLibrary.GetExport of the
    loaded handle, slot offsets and function-pointer signatures == the
    LibraryImports, the generator's layouts == the managed structs, calls and
    a GPU round trip through the table) and CodebrixHandoffTests (layouts ==
    the header's asserts).
  * Not run by the gate but worth doing after a generator change (verified
    2026-10-13 with gcc/clang/g++ and rustc 1.99): compile a file that
    includes codebrix_wgpu_procs.h (with webgpu.h, wgpu.h, codebrix_wgpu.h
    beside it) as C11 and C++17, and assign &wgpuX to every table member in
    C++ (exact type check); rustc --crate-type lib a module that includes the
    .rs, with and without --cfg codebrix_wgpu_direct, assigning
    Some(direct::wgpuX) to every member.

MERGE RULES (the reference Go generator's validator.go): duplicate constants,
structs, callbacks, functions, enum/bitflag entries and object methods are
errors; re-declaring an enum / bitflag / object requires `extended: true`;
extended bitflag entries need explicit values; an extension struct's `extends`
must name a declared struct. Stricter than Go: unresolved type references and
`extended` without a base are errors too.

MAPPING RULES (C -> C#), all in tools/.../Model/ApiModelBuilder.cs:
  * Names: the Go generator's PascalCase (upper-case the first character and
    each character after '_', drop those '_', keep every other character's
    case; "__" yields a literal '_'). C type = WGPU + PascalCase(name); C# type
    = PascalCase(name) - the WGPU prefix becomes the namespace. Enum value C
    name = WGPUEnum_Entry; C# member = PascalCase(entry), prefixed with the
    enum's last word when it starts with a digit (TextureDimension.Dimension2D).
    Parameters: camelCase, C# keywords escaped with '@'. The extension prefix is
    OFF (the Go generator's -ext-prefix=false), so wgpu/codebrix names are not
    prefixed: codebrix_get_api_version -> wgpuCodebrixGetApiVersion.
  * Functions: global `functions` -> wgpu<Name>; object methods ->
    wgpu<Object><Method> with the object handle first; every non-extended
    object gets <Object>AddRef / <Object>Release; every struct with
    free_members gets wgpu<Struct>FreeMembers(struct BY VALUE); webgpu.h's
    hand-written wgpuGetProcAddress is added. Each is
    `[LibraryImport("codebrix_wgpu", EntryPoint = "<C name>")] public static
    partial <ret> <CNameWithoutWgpu>(...)` on `public static unsafe partial
    class WebGpu`. SetLastError false, nothing marshalled (the assembly has
    DisableRuntimeMarshalling). A function with `callback:` returns Future and
    takes <Callback>CallbackInfo by value as its last parameter.
  * Types: bool -> uint (WGPUBool); the three string kinds -> StringView
    {byte* Data; nuint Length}; uint16/32/64 -> ushort/uint/ulong; usize ->
    nuint; int16/32 -> short/int; float32 (+nullable) -> float; float64
    (+supertype) -> double; c_void -> void (only behind a pointer); enum.x /
    bitflag.x / struct.x / object.x -> the generated type; typedef.x -> its
    primitive; `pointer:` adds '*' (const or not). array<T> -> nuint
    <singular>Count + T* <name>, count FIRST, the data always a pointer (even
    without `pointer:` - matches the native header's rendering).
  * Structs: [StructLayout(Sequential)] public unsafe struct, members in C
    order. extensible / extensible_callback_arg: first field ChainedStruct*
    NextInChain. extension: first field ChainedStruct Chain, plus
    `public const SType StructType` when SType has the matching member.
    StringView and ChainedStruct {Next; SType} are built-ins (the Go template
    hand-writes them). A callback.x member -> <X>CallbackInfo.
  * Enums: `public enum X : uint`; value = block << 16 | (explicit value or
    entry index; null entries reserve an index). The block comes from the
    entry's namespace, else its enum's namespace, else the file: the file's own
    name -> its enum_prefix; `webgpu` -> 0x0000; `compatibility_mode` ->
    0x2000 (schema.json: an entry namespace applies "both its name prefix and
    its enum block"). Force32 is never emitted. `extended` enums merge into the
    base enum (SType gets the wgpu/codebrix tags).
  * Bitflags: [Flags] enum X : ulong (WGPUFlags is uint64_t); implicit value of
    entry i = 2^(i-1) (entry 0 = 0), value_combination = OR of the named
    entries. Names are the WebGPU names (BufferUsage, ShaderStage - no "Flags"
    suffix).
  * Callbacks: the function pointer type is
    delegate* unmanaged[Cdecl]<args..., void* userdata1, void* userdata2, void>
    and <X>CallbackInfo = {ChainedStruct* NextInChain; [CallbackMode Mode - only
    style callback_mode]; Callback; void* Userdata1; void* Userdata2}. LEGACY
    rule: a callback whose LAST declared argument is named `userdata` (wgpu.h's
    WGPULogCallback) keeps exactly its declared arguments, gets no userdata1/2
    and no info struct; a function argument of type callback.x is that bare
    function pointer.
  * Handles: one `public readonly struct <Object> : IEquatable<>` per
    non-extended object, { IntPtr Handle; ctor; Null; IsNull; Equals;
    GetHashCode; ToString; == / != }.
  * Constants: `public static class Constants`; usize_max -> static readonly
    nuint (nuint.MaxValue is not a constant), uint32_max / uint64_max / numbers
    -> const uint / ulong, nan -> const float.
  * Docs: YAML `doc` -> XML. @ref X / \ref X -> <see cref> when X is a
    generated symbol (type, enum value, function, constant, Struct::member),
    <c>X</c> for other WGPU/wgpu names, plain text for documentation-page
    names; `code` -> <c>; [text](link) -> text; **bold** / *em* -> text; XML
    escaped; blank lines -> <para>. Empty / "TODO" docs become a one-line
    summary naming the C symbol ("Mirrors <c>WGPUFoo_Bar</c>.").
  * StructLayouts.g.cs lists EVERY struct (spec structs, the two built-ins and
    every callback-info struct) by C name; the native's
    wgpuCodebrixGetStructLayout must know all of them.

TESTS OF THE GENERATOR (tests/CodeBrix.WebGpu.BindingGenerator.Tests):
fixture YAMLs (Fixtures/webgpu.yml + ext.yml) cover enum blocks, bitflags,
chained structs, callback info, string views, optional pointers, 64-bit and
size_t fields, arrays, typedefs and the legacy callback; the model tests pin
the rules above; CSharpRendererTests compare every output with
Golden/<file>.golden. After an INTENDED template change:

    CODEBRIX_WEBGPU_UPDATE_GOLDEN=1 dotnet tests/CodeBrix.WebGpu.BindingGenerator.Tests/bin/Debug/net10.0/CodeBrix.WebGpu.BindingGenerator.Tests.dll
    (rebuild, run again without the variable, review the Golden/ diff)


THE SPECIFICATIONS
==================

specs/wgpu.yml - HAND-MAINTAINED. The release has no wgpu.yml; this file is a
schema-valid transcription of the release's ffi/wgpu.h (all 26 functions, every
struct, enum, bitflag, the SubmissionIndex typedef and the log callback), with
the header's own comments as docs. Its header comment records its provenance
(trunk commit 6f7d734be9bb5d1b3f0f48c9eb3019eec1eaa21a's wgpu.yml, which was
neither schema-valid nor the release API) and the transcription rules (acronym
casing, `namespace: webgpu` for wgpu.h's 0-based enums, the display-handle
union typed as its largest variant, const uint8_t* as c_void, Force32 omitted).
HeaderParityTests parse the release webgpu.h and wgpu.h with a small C scanner
and require, in BOTH directions, every function name + parameter count and
every struct name + member list (array members as count + data, chain headers
included) to match the model. After a bump: run the generator tests and edit
wgpu.yml until parity passes.

specs/codebrix.yml - THE contract of the codebrix_wgpu extras (enum_prefix
0x000C). Change it deliberately: any change of shape or meaning bumps the
`api_version` constant (the managed side refuses a native whose
wgpuCodebrixGetApiVersion differs from Constants.ApiVersion), and any added
function changes the export set, so all nine natives must be rebuilt before
the next publish. The hand-off structs (WGPUCodebrixDeviceHandoff 64 bytes,
WGPUCodebrixFrameHandoff 56) keep their own layout versions: an api_version
bump changes only the apiVersion value they carry. The out-param structs
carry no size field - their layout is that of the contract version. Several
contract pieces are DERIVED, not hand-kept:
  * the capability status table: proc-table-notes.txt's leading keyword per
    note (ABORTS: / ABORTS / UNSUPPORTED: / NOTE: - the generator refuses any
    other start) + the backend from the symbol name (Vulkan / D3d12 / Metal)
    -> codebrix-wgpu/src/proc_status.rs (GENERATED, compiled into
    wgpuCodebrixGetProcStatus, which adds NotAvailableOnBackend from the
    build's cfgs; the same file holds the name -> address table behind
    wgpuGetProcAddress) and the static tables in codebrix_wgpu_procs.h / .rs and
    ModuleInterop.g.cs. Changing a note's keyword changes what the loaded
    library reports, so it needs a native rebuild like any other change.
  * the native fix set: codebrix-wgpu/applied-patches.txt (GENERATED from
    wgpu-native-tools/patches/*.patch; build.rs compiles it into
    wgpuCodebrixGetBuildInfo's `patches`; the build scripts copy only
    wgpu-native/ and codebrix-wgpu/ into scratch, so the list travels with
    the crate). Adding a patch = generator --write, then rebuild; the Native
    test BuildInfo_patches_are_the_patches_folder_in_apply_order fails until
    the loaded native carries the new list.
  * every out-param struct needs an android/layout-check.c assert beside the
    gen-layouts.sh table (the Android gate compiles it with -Werror).
The fault-listener fan-out lives in codebrix-wgpu/bridge/bridge.rs
(device_fault_hook) and depends on wgpu-native's private field
ErrorSinkRaw::uncaptured_handler, on DeviceLossState::handler (patches/0027) and
on the default handler functions (which patches/0016 makes log instead of ending
the process; listeners run before them): re-check them on every wgpu-native
bump. The fan-out keeps the application's callbacks and decides itself when they
run: the device-lost one once, the uncaptured-error one not after it; an error
that then has no listener either is logged. A listener is removed by its id
through HUBS, whose lock keeps the hub alive, and never through the device handle:
that may be a released one (the comment above FaultHub has the lock order).
DefaultFaultHandlerTests covers the default handlers with and without a
listener, DeviceLossTests the device-lost callback.

specs/expected-exports.txt - GENERATED. The native gate compares every built
library's export table with it (ignoring '#' lines): nothing missing, nothing
extra. A binding importing a function no native exports, or a native exporting
one the binding lacks, fails at gate time.


NATIVE LIBRARIES
================

One native per RID, named codebrix_wgpu, built from wgpu-native-tools/
codebrix-wgpu (our cdylib; links wgpu-native as an rlib via the scratch-only
patch and re-exports its symbols; adds the wgpuCodebrix* extras). Two build
patches (0001 rlib, 0002 the bridge module line) plus the behaviour fixes 0003
onward (error scopes with the Internal filter, absent pipeline-layout slots,
zero-initialized workgroup memory, WGPU_WHOLE_MAP_SIZE maps, a non-aborting
DevicePoll / InstanceProcessEvents, surface usage flags, WGPUBool results,
failures that are reported instead of ending the process, functions upstream
left unimplemented) are applied to a scratch copy by every script; each patch
header says what, why and its provenance (wgpu-native-tools/patches/README.txt lists them). A built
native names its fix set in wgpuCodebrixGetBuildInfo's `patches`. Beside every
binary: LICENSE-WgpuNative.txt (identical bytes on every RID). Details, gates
and build records: wgpu-native-tools/README.txt and BUILD-PROVENANCE.txt.

    RID             built by        where / how
    linux-x64       agent/maint.    wgpu-native-tools/linux (container, manylinux 2.28)
    linux-arm64     agent/maint.    wgpu-native-tools/linux (container, manylinux 2.28)
    linux-riscv64   agent/maint.    wgpu-native-tools/linux (manylinux 2.39 sysroot)
    android-arm64   agent/maint.    wgpu-native-tools/android (NDK, API 33, 16 KB pages)
    android-x64     agent/maint.    wgpu-native-tools/android
    win-x64         JEREMY          wgpu-native-tools/windows/build-win-x64.ps1 (MSVC)
    win-arm64       JEREMY          wgpu-native-tools/windows/build-win-arm64.ps1 (MSVC)
    osx-arm64       JEREMY          wgpu-native-tools/macos/build-osx-arm64.sh
    osx-x64         JEREMY          wgpu-native-tools/macos/build-osx-x64.sh

The four Windows/macOS scripts check and NAME their prerequisites (rustup with
the pinned toolchain and target, LLVM/libclang for bindgen, VS C++ tools /
Xcode CLT); they never install anything. Run them as:
    cd wgpu-native-tools\windows ; .\build-win-x64.ps1 ; .\build-win-arm64.ps1
    cd wgpu-native-tools/macos   && ./build-osx-arm64.sh && ./build-osx-x64.sh
(Linux and Android: wgpu-native-tools/linux/build.sh, android/build.sh; all
commands and the per-RID gate in wgpu-native-tools/README.txt.) The Windows
round has a recommended run, settled by Jeremy on 2026-10-17 and written up in
wgpu-native-tools/README.txt, "WINDOWS: THE RECOMMENDED RUN": Visual Studio's
own libclang through LIBCLANG_PATH, -CheckReproducible on both RIDs, win-arm64
cross-built from the x64 machine with -AdoptCrossBuild, then the managed proof
(dotnet test --solution in local-native mode, Debug). Publish only when all nine are
committed under src/CodeBrix.WebGpu.Native/runtimes/.

wgpuGetVersion reads WGPU_NATIVE_VERSION at COMPILE time; every build must set
it (v29.0.1.1), or the library reports 0 and the version test fails.

THE SOURCE RULE (ruling of 2026-12-22; it replaces the crates.io ruling of
2026-10-11): everything that ships in a package of this repository is built from
source that is IN this repository. No build fetches source or assets from
anywhere. So every Rust crate is vendored: wgpu-native-tools/vendor/ holds every
crates.io crate codebrix-wgpu/Cargo.lock names, unmodified, and
codebrix-wgpu/.cargo/config.toml makes cargo read them there and turns its
network off. wgpu-native, webgpu-headers and the crates that patches change
(wgpu-hal and naga) are vendored beside it. What a build machine still brings is
its TOOLS: the Rust toolchain (with its standard library), the C toolchains, the
NDK, the container images. wgpu-native-tools/revendor.sh makes vendor/ from
Cargo.lock and `revendor.sh --check` proves it is exactly the lock. `cargo
update` is never run casually: a lock change is a deliberate, recorded upstream
bump. A crate that a patch must change moves out of vendor/ to a folder of its
own, as wgpu-hal and naga did, with a [patch.crates-io] line in codebrix-wgpu/Cargo.toml.


BUMPING WGPU
============

PIPELINE CACHES (contract v4, patches/0011; added 2026-10-26). The audit of
2026-10-22 by CodeBrix.Graphics3D.Cycles found that wgpu-native advertises
WGPUNativeFeature_PipelineCache but exports nothing that can use it, so every
first run on Vulkan recompiled every pipeline. Upstream has no release with
pipeline caches; open draft PR gfx-rs/wgpu-native #618 (2026-07-11, unmerged)
adds them to wgpu.h. Because the shipped include/wgpu.h must stay upstream's
own bytes, the C API is in codebrix.yml / codebrix_wgpu.h under CodeBrix names
with #618's shapes:
  - WGPUCodebrixPipelineCache (object) and WGPUCodebrixPipelineCacheDescriptor
    { nextInChain, label, data, dataSize, fallback };
    wgpuCodebrixDeviceCreatePipelineCache, wgpuCodebrixPipelineCacheGetData
    (two-call size / fill; returns the full size), AddRef, Release;
  - WGPUCodebrixPipelineDescriptorExtras { chain, pipelineCache }, ONE struct
    for compute and render pipeline descriptors (as #618), sType
    WGPUSType_CodebrixPipelineDescriptorExtras = 0x000C0001 (codebrix.yml
    extends s_type; the header declares it as enum WGPUCodebrixSType, the way
    wgpu.h declares WGPUNativeSType);
  - wgpuCodebrixAdapterGetPipelineCacheKey: Rust wgpu's pipeline_cache_key,
    "wgpu_pipeline_cache_vulkan_<vendor>_<device>" (the driver version is not
    in the key: wgpu-core's header and the driver validate it inside the data).
patches/0011 is two lines in wgpu-native's pipeline creation (`cache: None`
-> bridge::pipeline_cache_of_chain); the handle and the chain walk are in
codebrix-wgpu/bridge/bridge.rs, the exports in src/codebrix.rs.
Semantics worth knowing (wgpu-core 29.0.3): only Vulkan adapters offer the
feature and creation requires it, so elsewhere creation is a Validation error
and returns an invalid cache (never an abort); `fallback` turns truncated,
corrupt, outdated and newer-wgpu data into an empty cache, but data from a
DIFFERENT adapter is an error either way. Proc status: the generator's
ModuleInterop.BackendOf treats "PipelineCache" symbols as Vulkan-backend
functions (NotAvailableOnBackend on macOS) except AddRef / Release, which are
Implemented everywhere. Fences: tests/.../PipelineCacheTests (the two
"compiled_through_a_cache_fills_it" tests fail on the unpatched engine) and
the smoke test's "chained cache grew" check. When a vendored release contains
#618 (or its successor), drop 0011, move the binding to upstream's names and
bump api_version. The consuming design is in
CodeBrix.Graphics3D.Cycles/MAINTAINER-README.txt, "PIPELINE CACHE (AUDIT OF
THE SHIPPED RUNTIME)"; that repository raises its pin to the first Native
package that ships contract v4.

The whole point of the tooling: a new wgpu-native release is a sequence of
commands, with hand edits only where the C API itself changed.

  1. wgpu-native-tools/refresh-upstream.sh <wgpu-native tag>
       downloads the tag + the webgpu-headers commit it pins, records sha256s
       (UPSTREAM.txt, upstream-downloads/), replaces the vendored trees,
       re-applies patches/ to a scratch copy (fails loudly if one no longer
       applies) and prints the function/struct/enum delta. Re-check every
       behaviour patch (0003 onward) against the new release: drop one that
       upstream now fixes (its header names the upstream PR / commit where
       there is one), then --write so applied-patches.txt follows.
  2. Edit wgpu-native-tools/specs/wgpu.yml for whatever wgpu.h changed, until
         dotnet test tests/CodeBrix.WebGpu.BindingGenerator.Tests (HeaderParityTests)
     passes. (webgpu.yml needs no edits - it is upstream's.)
  3. dotnet run --project tools/CodeBrix.WebGpu.BindingGenerator -- --write
     (if the YAML SCHEMA itself changed, the generator model is the one place
     to fix: Model/SpecFileReader.cs + Model/ApiModelBuilder.cs, then the
     golden files.) This also regenerates the native-module function table,
     codebrix_wgpu_procs.h / .rs - an added or changed function changes the
     table's count / signature hash, so modules must be rebuilt against the
     new package; review proc-table-notes.txt against the engine's new
     limits (an entry naming a removed function fails the generator).
  4. Update the codebrix-wgpu crate for the new wgpu-core/hal APIs; if
     codebrix.yml changes, bump its api_version and edit codebrix_wgpu.h to
     match (--check names every difference).
  5. wgpu-native-tools/build-host.sh   (host build + smoke test)
  6. dotnet test --solution CodeBrix.WebGpu.slnx -p:UseLocalNativeProject=true
     (Debug and Release, local mode so Skia/Graphics test the new Native; every
     struct layout, the export list, the GPU round trips)
  7. The nine builds (five here, four by Jeremy), each through the gate
     (exports == expected-exports.txt, dependencies, floor, licence file,
     smoke test, reproducibility); adopt into src/.../runtimes/.
  8. Update the version facts in this file, THIRD-PARTY-NOTICES.txt and
     wgpu-native-tools/README.txt; build Release; check the nupkg; publish.


PACKAGING / PUBLISHING
======================

The library csproj carries the canonical date-stamped version block (1.<years
since 2026>.<day of year>.<minute of day>, UTC); GeneratePackageOnBuild makes a
fresh nupkg on every build. The package contains lib/net10.0 (dll + xml),
README.md, AGENT-README.txt, THIRD-PARTY-NOTICES.txt, LICENSE,
icon-codebrix-128.png, runtimes/<rid>/native/{native, LICENSE-WgpuNative.txt}
and include/ (webgpu.h, wgpu.h, codebrix_wgpu.h straight from
wgpu-native-tools/, the generated codebrix_wgpu_procs.h / .rs, and
LICENSE-WgpuNative.txt from wgpu-native-tools/licenses/ - it carries the
webgpu.h BSD-3 and wgpu-native MIT texts). include/ is in DefaultItemExcludes
like runtimes/, and is a root folder NuGet gives to no consumer build.
The runtimes item uses PackagePath="runtimes\" BARE - spelling %(RecursiveDir)
out as well doubles the path; check the nupkg after any csproj change
(PackageContentTests). The generator and the test projects are not packable.
Jeremy publishes.

HOW SKIA AND GRAPHICS REFERENCE NATIVE (UseLocalNativeProject). Each of
src/CodeBrix.WebGpu.Skia and src/CodeBrix.WebGpu.Graphics carries, in its own
csproj (no shared props file):

  * default, UseLocalNativeProject=false: a PackageReference to the PUBLISHED
    CodeBrix.WebGpu.Native.MitLicenseForever at the version pinned in that
    csproj. This is the only form that may be packed and published; the
    nuspec then depends on exactly the pinned version. Before the first Native
    publish the pin was a placeholder, and every default build/restore
    of Skia, Graphics, their tests and the samples failed with
      error NU1101: Unable to find package CodeBrix.WebGpu.Native.MitLicenseForever.
      No packages exist with this id in source(s): ..., nuget.org
    (NU1102 "Unable to find package ... with version (>= V)" once some other
    version exists).
  * -p:UseLocalNativeProject=true (or flipping the default in the csproj for
    a while): a ProjectReference to this repo's src/CodeBrix.WebGpu.Native
    instead - for building before the pinned Native is on nuget.org, and for
    changing Native and Skia/Graphics together. It also turns
    GeneratePackageOnBuild off, and packing in this mode stops with the error
    "UseLocalNativeProject=true is for local development only...". It is a
    global property, so it reaches every project of one command: pass it on
    every build / test / run command of the solution, the tests and the
    samples. Their committed-native copies switch themselves (see TESTING).
  Never configure a local folder as a NuGet source holding a freshly built
  Native package: every Native build restamps its version, so such a source
  could shadow nuget.org and Skia/Graphics would be built against a Native
  version that was never published.

PUBLISHING SKIA AND GRAPHICS. (1) Publish CodeBrix.WebGpu.Native (note its
version V); (2) wait until nuget.org lists V; (3) in BOTH
src/CodeBrix.WebGpu.Skia/CodeBrix.WebGpu.Skia.csproj and
src/CodeBrix.WebGpu.Graphics/CodeBrix.WebGpu.Graphics.csproj replace the
pinned Native version with V (the UseLocalNativeProject default is already
false); (4) build and test in the default mode (Release and Debug) - this
packs each into its bin/<configuration>/, and PackageContentTests check that
very nupkg, including that its Native dependency is exactly V; (5) pack and
push Skia and Graphics. The two packages do not depend on each other, so
they can be published in either order after Native.
  Skia nuspec: dependencies CodeBrix.WebGpu.Native.MitLicenseForever V and
  SkiaSharp, nothing else. Graphics nuspec: exactly three
  dependencies - CodeBrix.WebGpu.Native.MitLicenseForever V,
  CodeBrix.Imaging.ApacheLicenseForever (the published version that replaces
  the temporary pin, see VERSIONS AND DEPENDENCY PINS) and
  CodeBrix.Graphics3D.Gltf2.MitLicenseForever.
  Verified 2026-10-14 with a scratch copy of the repository whose pin named a
  Native packed into a scratch folder feed (passed with --source on the
  command line, packages restored into a scratch NUGET_PACKAGES): Skia and
  Graphics nuspecs depend on exactly that version, the tests and the
  desktop sample load the natives from the Native package (no committed-native
  copy, no duplicate-file warnings), and the Android APK's lib/<abi>/ folders
  hold the package's libraries.


THE PUBLISH SEQUENCE (all three packages, from the repository root)
  Never `dotnet nuget push` from an agent session - Jeremy publishes.
  0. Gate: Release + Debug builds 0 warnings / 0 errors, `dotnet test
     --solution CodeBrix.WebGpu.slnx` in both configurations (0 failed; only
     the documented skips), `dotnet run --project
     tools/CodeBrix.WebGpu.BindingGenerator -- --check` clean, the
     forbidden-word grep empty. Before the pinned Native exists on nuget.org
     this gate runs with -p:UseLocalNativeProject=true on every build and
     test command (the Skia and Graphics PackageContentTests then skip).
     Commit and push; the nuspec records the HEAD commit.
  1. dotnet pack src/CodeBrix.WebGpu.Native -c Release -o <folder>
     -> CodeBrix.WebGpu.Native.MitLicenseForever.<V>.nupkg (about 23 MB).
     (GeneratePackageOnBuild is on, so pack does not build: run it after the
     Release build of step 0.)
     Check: NO dependencies; lib/net10.0/CodeBrix.WebGpu.Native.dll + .xml;
     README.md (# CodeBrix.WebGpu.Native), AGENT-README.txt,
     THIRD-PARTY-NOTICES.txt, LICENSE, icon-codebrix-128.png;
     runtimes/<rid>/native/ for all nine RIDs, each native beside
     LICENSE-WgpuNative.txt; include/ = webgpu.h, wgpu.h, codebrix_wgpu.h,
     codebrix_wgpu_procs.h, codebrix_wgpu_procs.rs, LICENSE-WgpuNative.txt;
     nothing else (no pdb, no test assets). Publish it; note V.
  2. Wait until nuget.org lists V (the next restores need it).
  3. Pin V in the Skia and Graphics csprojs (PUBLISHING SKIA AND GRAPHICS
     above); build Release and Debug and run the tests in the default mode;
     commit.
  4. dotnet pack src/CodeBrix.WebGpu.Skia -c Release -o <folder>
     Check: dependencies = CodeBrix.WebGpu.Native.MitLicenseForever V and
     SkiaSharp only; lib dll + xml and the five documents (README.md
     = src/CodeBrix.WebGpu.Skia/README.md); no runtimes/. Publish.
  5. dotnet pack src/CodeBrix.WebGpu.Graphics -c Release -o <folder>
     Check: dependencies = CodeBrix.WebGpu.Native.MitLicenseForever V,
     CodeBrix.Imaging.ApacheLicenseForever (the pinned, published version) and
     CodeBrix.Graphics3D.Gltf2.MitLicenseForever only; lib dll +
     xml and the five documents (README.md =
     src/CodeBrix.WebGpu.Graphics/README.md); no runtimes/. Publish.
     (4 and 5 are independent of each other.) Tag the commit as usual.
  Inspect a nupkg with `unzip -l <file>` and `unzip -p <file> '*.nuspec'`.
  The PackageContentTests classes (one per package test project) assert the
  same. Native's reads the newest nupkg in its bin/<configuration>/. Skia's
  and Graphics' read the nupkg produced by the SAME build as the library
  under test (bin/<configuration>/<id>.<that assembly's version>.nupkg, never
  a stale one) and assert its Native dependency equals the pinned version;
  both facts come from AssemblyMetadata the csproj stamps into the library
  (CodeBrix.WebGpu.Native.Reference = Package or Project,
  CodeBrix.WebGpu.Native.PackageVersion = the pin). In local mode
  (UseLocalNativeProject=true) no package is built and they skip with that
  reason. All of them check: the file set (every expected file present and
  nothing else beyond NuGet's own package metadata; Native's runtimes/ equal
  to the committed natives and include/ to the six native-module files;
  Skia's and Graphics' no runtimes/, Graphics' also no font or OFL file),
  documents byte-identical to their sources, metadata (id, date-stamped
  version, MIT expression, icon, readme, repository URL) and dependencies.

VERSIONS AND DEPENDENCY PINS
  Package versions need no bump: every pack stamps 1.<years since
  2026>.<day of year>.<minute of day> (UTC). Two packs in one UTC minute get
  the same version - never publish two from one minute.
  A dependency pin moves deliberately, in one change: the csproj
  PackageReference, the PackageContentTests dependency assertion and, for
  SkiaSharp, the test / sample SkiaSharp.NativeAssets.* versions (same version
  as SkiaSharp). No README file names a NuGet package version, this one
  included: the csproj files are the only record. The Native pin is the
  exception: it lives only in the Skia and Graphics csprojs (their
  PackageContentTests read it from the library's AssemblyMetadata), and it
  moves with every Native publish that Skia/Graphics should pick up
  (HOW SKIA AND GRAPHICS REFERENCE NATIVE, above).
  JPEG XL FOLLOW-UP: DONE. The CodeBrix.Imaging pin moved to a version
  with JPEG XL stills, animation and HDR. Graphics decodes JPEG XL
  textures to sRGB (Images/ImageUpload.JxlTextureDecoder: TargetColor Srgb,
  PQ/HLG tone mapped for a 255-nit display), reads JPEG XL frame durations
  in AnimatedTexture.ReadDurations (ticks at the file's ticks-per-second),
  and decodes .jxl environments to linear light with the HDR range kept
  (ImageUpload.JxlHdrDecoder: TargetColor LinearSrgb). Every JXL
  test file is made in-test with Imaging's encoder (tests/.../TestJxl.cs).
  Still not animated by Imaging: animated WebP (refused by its decoder) and
  APNG (the PNG decoder reads the default image only). Releasing this = the
  usual gate, then republish Graphics only (against the already published
  Native).
  DEPENDENCY BUMP (release 2): Imaging and Gltf2 (the samples' Gltf2 pins
  too). Graphics relies on:
  Configuration.Clone() being an independent copy (ImageUpload.Decoding owns
  its format manager - ImageUploadTests), JxlTargetColor.LinearSrgb for .jxl
  environments (the managed extended inverse sRGB curve is gone; TestJxl
  builds its linear fixture with JxlEncoder.ColorEncoding = LinearSrgb), and
  Gltf2's sparse quaternion / multi-dimension accessors (sparse rotation keys
  - GltfModelLoaderTests; the older Gltf2 threw NotImplementedException).


CODING CONVENTIONS
==================

The CodeBrix family rules: net10.0 only; NRT off (no `?` on reference types,
no `!`); no ImplicitUsings, no global usings; file-scoped namespaces; usings at
the top, System first; XML docs on every public member; no NoWarn, no pragma
suppressions; no third-party NuGet in the Native library (the Skia library
references SkiaSharp only - never SkiaSharp.* siblings or native assets).
Tests: <Class>Tests.cs,
snake_case names (Member_does_x or plain snake_case), //Arrange //Act //Assert,
expression bodies for one-statement tests, SilverAssertions,
TestContext.Current.CancellationToken on cancellable calls. Generated code
follows the same rules - fix the templates, never the output.


THE SKIA PACKAGE
================

Goal (Jeremy): an SKSurface from any C# application on a supported platform is
handed to the library and WebGPU writes into it as fast as possible; a surface
created on a GRContext over Vulkan, Metal or Direct3D 12 gets the zero-copy
path. The library picks the tier and REPORTS it.

SkiaSharp facts that shaped the design (probed by reflection over SkiaSharp,
net10.0):
  * GRContext.CreateVulkan / CreateMetal / CreateDirect3D exist; the Linux and
    Windows natives contain the Vulkan backend, Windows also Direct3D, macOS
    Metal (macOS has no Vulkan in SkiaSharp).
  * GRVkBackendContext: VkInstance, VkPhysicalDevice, VkDevice, VkQueue,
    GraphicsQueueIndex (the FAMILY), MaxAPIVersion, Extensions
    (GRVkExtensions), VkPhysicalDeviceFeatures / Features2, GetProcedureAddress
    (delegate(string name, IntPtr instance, IntPtr device)), ProtectedContext.
    GRD3DBackendContext: Adapter, Device, Queue, ProtectedContext.
    GRMtlBackendContext: DeviceHandle, QueueHandle.
  * GRBackendTexture(w, h, GRVkImageInfo) / (w, h, GRD3DTextureResourceInfo) /
    (w, h, mipmapped, GRMtlTextureInfo); SKSurface.Create(GRRecordingContext,
    GRBackendTexture, origin, colorType); SKImage.FromTexture /
    FromAdoptedTexture.
  * MISSING: no way to get the texture behind an SKSurface or SKImage
    (no GetBackendTexture / GetBackendRenderTarget; GRBackendTexture /
    GRBackendRenderTarget only return GL info); no mutable-state API (Skia's
    setBackendTextureState, flush with a new MutableTextureState) - the
    Vulkan layout / D3D12 state Skia leaves a texture in can neither be read
    nor requested; GRVkExtensions cannot list its extensions. SkiaSharp also
    exposes Graphite (SKGraphiteContext, incl. a Vulkan backend texture with
    an explicit layout) - not used; Ganesh (GRContext) is what applications
    have.

Tiers (WebGpuSkiaTier): Unavailable < Headless < Readback < GpuCopy < ZeroCopy.
  ZeroCopy  the SKSurface is created by the library over a wgpu texture on the
            shared device (Create(device, grContext, w, h)), or the app
            describes its surface's native texture (WebGpuSkiaSurfaceBacking)
            and the library wraps it with CreateTextureFrom* (initial state
            Undefined, because nobody tells it the real one, so the surface's
            content at creation is not preserved).
  GpuCopy   app surface on the shared GRContext: wgpu renders into its own
            texture; SkiaSharp draws a cached SKImage over that texture onto
            the surface (BlendMode.Src).
  Readback  everything else: texture -> buffer -> MapAsync -> drawn from the
            mapped memory.
  ReadbackCount counts every GPU-to-CPU transfer; tests assert 0 for ZeroCopy
  and GpuCopy.

Synchronisation model (one native queue shared by wgpu and Skia on the owned
route, so submission order orders the GPU work; barriers handle memory):
  * BeginWebGpuPass: GRContext.Flush() + Submit(sync = !SharesQueueWithSkia),
    then a fresh wgpu encoder. ZeroCopy adds TransitionTexture(CopySrc) +
    TransitionTexture(ColorTarget): Skia leaves the image in COLOR_ATTACHMENT,
    which wgpu already believes, so wgpu would record NO barrier before its
    pass - the detour records the barrier that orders Skia's writes before
    wgpu's (two transitions per frame; the timing test includes them).
  * EndWebGpuPass: ZeroCopy -> TransitionTexture(ColorTarget) (what Skia was
    told when the surface was wrapped: VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL
    / D3D12_RESOURCE_STATE_RENDER_TARGET); GpuCopy -> ShaderResource (Skia's
    SKImage was wrapped as SHADER_READ_ONLY_OPTIMAL / PIXEL_SHADER_RESOURCE, so
    sampling needs no Skia-side transition and both sides agree); submit.
    Not sharing a queue (adopted Metal): DevicePoll(wait) after the submit.
  * New textures are cleared once by wgpu at creation: otherwise wgpu's lazy
    zero-init would wipe whatever Skia drew before the first wgpu pass.
  * The one rule the app must keep: in ZeroCopy, between passes only DRAW into
    the surface (a Skia ReadPixels/Snapshot moves the image to TRANSFER_SRC /
    SHADER_READ and neither side can tell the other). Fix would need the
    SkiaSharp mutable-state API.
  * Skia on the owned Vulkan route is given MaxAPIVersion = min(reported, 1.1)
    and an all-false VkPhysicalDeviceFeatures (the engine does not report
    which core features it enabled). With the reported 1.4 Skia asked for
    vkTransitionImageLayout/vkCopyMemoryToImage, got NULL and refused the
    context (FIXLIST_webgpu_found_along_the_way_2026-10-11.txt).

Per-platform backend table:
  Linux/Android  owned: Vulkan, ZeroCopy (proven here, Intel UHD / Mesa)
                 adopted: AdoptVulkan, ZeroCopy + GpuCopy (proven here)
  Windows        owned: Direct3D 12 (default) - ZeroCopy;
                 owned: Vulkan (PreferredBackend = Vulkan) - ZeroCopy
                 adopted: AdoptVulkan works like Linux; AdoptDirect3D always
                 unavailable (the native's adopt returns Error - known limit)
  macOS          owned: Metal - ZeroCopy, sharing the WebGPU device's own
                 MTLCommandQueue (SharesQueueWithSkia = true); needs native
                 patches 0012-0013 - before them the engine returned a null
                 queue and CreateGrContext always returned null. Proven on
                 Jeremy's Apple Silicon Mac (M2 Pro), 2026-10-27: every Skia
                 test green (ZeroCopy 8056 / GpuCopy 9992 / Readback 728 fps,
                 512x512), the Graphics SkiaSharing tests too.
                 adopted: AdoptMetal - wgpu gets its own MTLCommandQueue, so
                 hand-overs wait (SharesQueueWithSkia = false); proven on the
                 same Mac (AdoptMetal_shares_the_applications_device). Intel
                 Macs (osx-x64): same code.

What Jeremy runs on the other machines (from the repository root; add
-p:UseLocalNativeProject=true to each command while the pinned Native is not
yet on nuget.org):
  Windows (D3D12 primary; Vulkan secondary + Vulkan owned when a Vulkan
  driver is present):
      dotnet build -c Release CodeBrix.WebGpu.slnx
      dotnet test --solution CodeBrix.WebGpu.slnx -c Release
      (or) dotnet tests\CodeBrix.WebGpu.Skia.Tests\bin\Release\net10.0\CodeBrix.WebGpu.Skia.Tests.dll
    Expect: device on Direct3D12, GRContext Direct3D, ZeroCopy/GpuCopy/
    Readback/backing tests green, AdoptVulkan + Create_with_vulkan_preferred
    green or skipped with a reason, AdoptDirect3D test asserting the
    "not supported by this native library" reason, AdoptMetal skipped.
  macOS (Metal):
      dotnet build -c Release CodeBrix.WebGpu.slnx
      dotnet test --solution CodeBrix.WebGpu.slnx -c Release
    Expect: device on Metal, GRContext Metal, AdoptMetal_shares_the_
    applications_device runs, AdoptVulkan tests skip (no Vulkan backend).
  Send back: the test summary and bin/Release/net10.0/skia-tier-timing.txt.


THE GRAPHICS PACKAGE
====================

Goal (Jeremy): a high-level graphics API over WebGPU - resources, pipelines, a
fast 2D path and a basic 3D path - usable without raw binding calls, sharing a
device with the Skia package without referencing it.

Design decisions:
  * Context: GraphicsContext.Create / TryCreate request instance (backends
    from GraphicsBackend; Default = Primary), adapter and device with an
    uncaptured-error and a device-lost callback. Callbacks carry an integer id
    (Interop/ContextRegistry, weak references) instead of a GCHandle, so a late
    callback never dereferences a freed handle. They only enqueue (the native
    holds the device's error lock while calling); events are raised from
    Poll / GraphicsFrame.Submit. Wrap(Device, Queue, Instance, Adapter) AddRefs
    every handle and Releases only its own references - dispose order against
    the owner does not matter - and installs no callbacks.
  * Errors: every object creation runs inside a Validation error scope
    (push / create / pop; the native calls the pop callback synchronously) and
    throws GraphicsException / ShaderCompilationException with the native
    message. Every *SetLabel does nothing in this native; labels go in the
    descriptors.
  * Lifetimes: GraphicsResource (private protected constructor) registers with
    its context and a sequence number; Dispose untracks; context Dispose
    releases survivors newest first. Composite resources (SpriteBatch,
    MeshRenderer, Mesh, LitMaterial, HeadlessRenderTarget, WindowSurface)
    create their children after registering themselves, so children are
    released first and the composite's own release is a no-op for them.
  * Presentation abstraction: RenderTargetView, a struct of colour view +
    format + size (+ optional depth view + format, sample count and resolve
    view). Pipelines are cached per TargetFormats (colour, depth, sample
    count) by the renderers. A view made with the public constructor has an
    UNDECLARED sample count (reported as 1); the library's own views
    (headless, window, shared target, WithResolve) declare theirs, and only
    those get RenderPass.SetPipeline's pipeline/target check - so code that
    did its own multisampling through a constructor-made view and
    RenderPassOptions.ResolveTarget keeps working unchanged. The check
    compares before it formats any message (no allocation per draw).
  * Multisampling (1 or 4 samples; Multisampling.PlanBuffers is the Rust
    crate's buffer plan): HeadlessRenderTarget and WindowSurface keep a
    single-sampled set (depth) and a multisampled set (colour + depth) and
    keep both while the size and format stay; GraphicsFrame.BeginRenderPass
    resolves into RenderTargetView.ResolveView unless the options name a
    resolve target. A window surface's texture cannot be multisampled, so the
    multisampled colour lives beside the surface and resolves into each
    acquired texture. Shared texture targets get BeginMultisampledFrame (the
    application's 4-sample textures resolving into the shared view; proven on
    the zero-copy, GPU-copy and headless tiers of WebGpuSkiaTarget).
    The 1-or-4 rule belongs to the library's OWN targets (headless targets,
    window surfaces, CreateMultisampledTexture, SetSampleCount); the public
    RenderPipelineBuilder.WithSampleCount takes any positive count and leaves
    its validation to WebGPU, so a pipeline for an application's own 2- or
    8-sample texture keeps building as it always did.
  * SHADER TEXT FROM THE RUST CRATE: the WebPlatform graphics crate's
    shaders/wgsl/*.wgsl files are the MASTER COPY of every shader that crate
    shares with this library or adds. Here they stay C# verbatim strings
    (@"" + a line break + the file's text; the files contain no double
    quotes), copied unchanged - change the Rust file first, then copy. The
    tone-map shader (EnvironmentShaders.ToneMap: preserve alpha, viewport row
    of a 48-byte uniform record) is the first one already in use; the
    model renderer's PbrBodyShader the second, ShadowDepthShader (its shadow
    passes) the third, EffectShaders (BloomRenderer, GlowLayer,
    ParticleSystem) the fourth, WaterShaders (WaveField, WaterRenderer and its
    SceneCapture) the fifth. Every one of them compiled
    unchanged on this wgpu-native release. PbrFeatures keeps the Rust bit
    layout: the twelve shader features are the low contiguous bits, the pipeline-only flags (Mirrored, Faded,
    BackFaces, FrontFaces = PipelineOnly) above them. The model renderer's
    CPU records follow the crate's pbr_data.rs exactly (Models/PbrData.cs):
    PbrFrameUniforms is 2048 bytes (camera, ambient, environment and eight
    directional lights in the first 400; then local lights, sun and spot
    shadows and the sun's cascades, zero until those features are drawn),
    PbrInstance 112 bytes (world, bases, emissive strength, tint + alpha,
    flags: receives shadows, dither code), PbrMaterialUniforms 256 bytes
    (flags.z = emissive x vertex colour), PbrDrawUniforms 48 bytes; the
    offsets are pinned by PbrDataTests against the WGSL struct order. When
    the Rust side changes a record, change the WGSL copy, the struct and the
    test together. Models/ModelDrawPlan.cs is model_draw_plan.rs (with this
    renderer's rest-pose sort and one-pass blending as its defaults: see the
    model shader note); Models/ModelBounds.cs is model_bounds.rs,
    Visibility/CullVolume.cs cull_volume.rs, Lighting/LocalLight.cs and
    LocalLightShading.cs local_lights.rs, Lighting/Shadows.cs shadows.rs
    (with ShadowSettings.cs its public settings), Models/ModelShadows.cs
    model_shadows.rs, Drawing3D/Ray.cs ray.rs and
    Drawing3D/OrbitController.cs the maths of orbit_controller.rs (methods
    taking plain values instead of the browser's canvas input),
    Models/LodInstance.cs lod_instance.rs, Models/LodDither.cs lod_dither.rs
    (LodDitherTests also pins the dither text of both WGSL copies),
    Queries/FrameTimer.cs frame_timer.rs, Effects/BloomRenderer.cs
    bloom_renderer.rs, Effects/GlowDrawing.cs and GlowLayer.cs
    glow_drawing.rs and glow_layer.rs, Effects/ParticleSystem.cs and
    ParticleMath.cs particle_system.rs and particle_math.rs (the PCG hash in
    unchecked uint arithmetic: the same bits as the shader), and Water/ the
    crate's water/ folder file for file (WaveMath.cs + WaveCore.cs
    wave_math.rs, WaveRainMath.cs wave_rain.rs, GerstnerMath.cs
    gerstner_math.rs, WaterMath.cs water_math.rs with the 2,544-byte
    WaterUniforms record pinned by WaterRendererTests against the WGSL,
    SceneCapture.cs scene_capture.rs; the browser's CanvasInput stirring
    became StirPress / StirMove / StirRelease taking field points). glam
    multiplies column vectors, so a Rust `a * b` of matrices is `b * a` here
    and glam's matrix row i is System.Numerics' column i (CullVolume's
    planes).
  * SHADOWS (Lighting/Shadows.cs, Models/ModelShadows.cs, wired in
    PbrModelRenderPath): Begin works out the pair's shadow passes (the sun's
    cascades - Shadows.ComputeSunCascades, one view = the single map - then
    the casting spotlights among the chosen local lights), writes them into
    the frame uniforms (PbrData.SetShadows / SetSunCascades) and takes a
    SHADOW-MAP SET (ModelShadows.TakeSet: one per pair with shadows in a
    frame, kept across frames, a map made again only when its size or the
    sun's layer count changes - the set's id then changes and the frame
    groups of the old id are dropped). A pair without shadows does none of
    this: no set, no map, the placeholder frame group, the old variants.
    DrawModel culls each instance with ModelDrawPlan.CullPasses against the
    view and every pass's volume (the FrustumCulling switch governs both, as
    in Rust); an instance out of view that casts is still bucketed for its
    shadow passes. THE ENCODER ORDER: Prepare (the pair's first finishing
    call) uploads the pair's instance records, then DrawShadowPasses records
    every pass - a depth-only RenderPass on RenderTargetView.FromDepth of the
    map layer, cleared to 1, depth pipelines keyed by
    ShadowDepthShader.FeaturesOf (single-sampled always, culling none, slope
    bias 2) - into a GraphicsFrame of the renderer's own (context.BeginFrame)
    and SUBMITS it at once. The queue writes made so far (instance, matrix,
    weight buffers, frame and light-matrix uniforms) are flushed with that
    submission, and the application's frame - owned, borrowed or a shared
    texture target's - is submitted later, so its draws read finished maps.
    Nothing the shadow passes read is rewritten later in the frame: later
    pairs write after the cursors (instances, matrices, weights, frame slots,
    light-matrix slots), a grown buffer is a new buffer, and draw uniforms
    and morph deltas are written once per model; the only in-place write is
    SetMaterialTextureTransform (documented: once per frame, before the first
    Begin). Each pair with shadows has its own set because the shadow
    submissions of all pairs run before the frame's own commands: one shared
    map would hold only the last pair's casters when the earlier pairs'
    draws read it. SunShadowMap is built from the frame uniforms
    (PbrData.SunShadowNumbers) so it agrees with what the shader tests.
  * FRUSTUM CULLING IS OFF BY DEFAULT here (on in the Rust crate): nothing
    existing changes unless the application asks. The culling step is in
    PbrModelRenderPath.DrawModel (the pair's first finishing call, where the
    world matrix and pose are read - not at Draw as in Rust); a culled
    instance is never copied into a bucket, and a model with no surviving
    instance gets no GPU state. Model.CullingBoundsMin/Max are worked out in
    two steps so loading stays cheap: ModelBounds.Measure (the vertices of
    skinned and morphed parts, in the Model constructor while the loader
    lends ModelContent.Vertices / SkinVertices - not kept) and
    ModelBounds.Sample (the clips, on first read). The renderer's CullVolume
    is one object updated in place at every Begin (no per-frame
    allocation); ModelRenderer.ViewVolume hands out that object.
  * LEVEL OF DETAIL: DrawLod / SelectLod choose at the CALL (the pair's camera
    position, view volume and shadow volumes exist from Begin), then queue
    each shown level's instances as QueuedInstance (instance, the object's
    World as a parent, the dither code); PbrModelRenderPath.DrawModel reads
    instance.World * parent and puts the code into InstanceLook.Dither at the
    pair's first finishing call, as for any instance. The plan already forms
    dithered runs and both shaders' DITHER_FADE variants (the PBR body and
    the shadow depth) do the rest. LodInstance.Bounds is worked out on every
    read (Rust caches it and drops the cache through level_mut; here levels
    and instance Worlds are plain mutable objects, so a cache could go
    stale). With FrustumCulling off (the default) nothing is culled whole.
  * EFFECTS are opt-in objects; nothing existing calls them. GlowDrawing is
    the one drawing of glows and particles (pipelines per TargetFormats,
    blend and vertex entry point; one 256-byte uniform slot per draw, grown by
    doubling per frame). BloomRenderer keeps one RGBA16Float chain texture
    with a mip-level view per step (native views, as MipmapGenerator makes
    them) and one bind group per view plus the last four scene textures;
    the chain and the scene share the "up" pipeline when both are
    single-sampled RGBA16Float. Its scene check is the FIXED Rust check
    (RGBA32Float only with float32-filterable AND float32-blendable). The
    glow layer counts glows added outside Begin/End until the next End
    reports them (Rust's begin resets the count, so its report never fires;
    reported for that repo). FrameTimer never blocks: a ring of four
    MapRead buffers, mapped with GpuBuffer.MapAsync at the BeginFrame after
    the copy (the frame has been submitted by then) and read at a later
    BeginFrame once the task completed; the shadow passes are not timed
    (as in Rust). ParticleSystem.Update throws InvalidOperationException on
    a second clock-moving call in the same frame (GraphicsFrame.Id, as
    WaveField.Update does), where the Rust crate's update silently runs both
    steps with the second call's parameters - a deliberate .NET difference.
  * GLTF ADDITIONS (opt-in or invisible by default): ModelNode.ExtrasJson is
    the node's extras as compact JSON with object members in ordinal order and
    fractional numbers in their shortest round-trip spelling (the Rust side's
    serde_json text; GltfModelLoader.ExtrasText), never the document's live
    JsonNode. ReadChannel checks a channel's node index itself
    (NodeIndexOf over TargetPointerPath) before channel.TargetNode, which
    throws past the end of the node list (a file read without validation,
    or a KHR_animation_pointer pointer the published Gltf2 does not
    validate); such a channel is left out with a warning (Rust refuses the
    document). ModelLoadOptions.MaxTextureSize halves like Rust's fitted_size
    but resamples with CodeBrix.Imaging's default resize (the reference
    converter's behaviour; Rust averages); the texture cache key includes it.
    ShareVertexData (default false, Rust's default true) shares by the
    accessors of every attribute and morph target plus the default weights.
  * TEXT is opt-in and new API in its own namespace
    (CodeBrix.WebGpu.Graphics.Text), so code importing CodeBrix.WebGpu.Graphics
    together with CodeBrix.Imaging.Fonts sees no new ambiguous names; the
    only additions outside it are SpriteBatch.DrawText and
    GraphicsContext.CreateTextTexture / CreateParagraphTexture. It is a port
    of the WebPlatform core crate's text module (font, shaping, measure,
    outline, raster, packer, atlas, atlas_upload, layout, paragraph) with
    these changes: CodeBrix.Imaging's font stack instead of harfrust /
    read-fonts (Font.ShapeText wraps TextShaper.ShapeText; a glyph's own
    offset is its ShapedGlyph place minus Imaging's pen, and a new cluster
    that moves the pen starts on it, because Imaging's pen jumps at tab
    stops; default-ignorable glyphs are dropped; a combining mark joins the
    cluster before it, as harfrust's default cluster level does); the
    character map, collection faces and glyph count are read by the small
    SfntReader / a binary search over TryGetGlyphMetrics, because Imaging
    keeps code point -> glyph id internal; line metrics are Imaging's
    FontMetrics (Ascender / Descender / LineGap, the same hhea / typo choice
    for the test fonts) with Rust's 0.8 / 0.2 em and cap / x-height
    fall-backs; text indices are UTF-16; errors are exceptions
    (GlyphAtlasException with GlyphAtlasError for Rust's AtlasError). THE
    RASTERISER is NOT a port of the Rust side's ab_glyph_rasterizer: it is
    the scanline polygon filler of CodeBrix.Imaging.Drawing.NoSkia
    (Raster/PolygonFiller.cs and PathFlattener.cs, copied into
    Text/CoverageFiller.cs and Text/OutlineFlattener.cs; own CodeBrix code,
    no notice), adapted to write an 8-bit coverage bitmap with non-zero
    winding, 16 sub-lines a row instead of 4 (an edge's height to 1/16 px)
    and a 0.05 px flattening tolerance. Horizontal coverage on each sub-line
    is exact, so vertical stems and subpixel offsets match the exact-area
    rasteriser (the ported raster tests hold to Rust's numbers); horizontal
    edges are within 1/16 px. Bidirectional text: Imaging's layout orders
    mixed-direction runs inside a line (Rust's does not); a line's direction
    flag is its first strong character's, as in Rust. The shelf packer grows
    taller first, then wider, exactly as Rust's: an atlas that starts very
    small fills its height with short shelves and can report Full early;
    the defaults (512 growing to 2048) are the tested ones.
  * WATER is opt-in; nothing existing calls it. THE FRAME ORDER is the
    renderer's contract: pass A (models, EndOpaque, skybox) on a
    HeadlessRenderTarget, CaptureScene outside any pass (a texture copy of
    the RESOLVED colour and one full-screen pass writing the depth into an
    R32Float copy - sample 0 of a 4-sample depth, which is why
    Multisampling.MultisampledUsage gives multisampled depth textures
    TextureBinding), then pass B LOADING colour and depth: water.Draw, then
    models.EndBlended(pass) (the G5 later-pass overload). Draw refuses a pass
    of another frame or target (WaterMath.DrawRefusal). The capture keeps its
    depth-reading bind groups per depth GpuTexture OBJECT (dropping those of
    disposed textures) and recognises the captured target by the live
    HeadlessRenderTarget, NEVER by a native view handle: a released handle is
    freed memory the next view made may reuse, so a handle-keyed cache hands a
    new target the old target's group (Rust keeps a clone of the view, which
    holds it alive; a raw handle holds nothing). A target made every frame
    hit this a few frames in a hundred - the capture copied the previous
    frame's depth (the water surface itself) and the water vanished;
    SceneCaptureTests pins it. The same rule holds for any cache in this
    library: key on the managed wrapper, check IsDisposed. Bind groups: 0 the
    uniforms (one 2,560-byte dynamic slot per surface per frame, the buffer
    doubled when a frame needs more), 1 the capture copies + a linear
    sampler (made again when the copies are), 2 the environment cube, the
    field picture (a 1 x 1 placeholder reads 0) and for fs_masked the mask,
    3 the sun's map with the water's own LessEqual comparison sampler (a
    1 x 1 Depth32Float placeholder without a map; SunShadowMap.ArrayView with
    cascades, through the WaterShaders.SurfaceCascaded variant). Pipelines by
    (TargetFormats, masked, cascaded). Local lights are chosen with
    LocalLightShading.Select and written with PbrData.SetLocalLights exactly
    as the model renderer does (no spot shadow layers). The wave field is
    three compute entry points in ONE compute pass per Update (disturb, the
    steps ping-ponging two height buffers, publish into the RGBA16Float
    storage texture); its CPU half (WaveCore) is shared with CpuWaveField,
    which the GPU tests compare against. Everything time-driven is computed
    in double on the CPU (phases, caustic and sheen flow offsets) so the
    shader never sees a growing number.
  * LOCAL LIGHTS: every Begin selects at most SceneLighting.MaxLocalLights
    (LocalLightShading.Select: lit, reach not outside the view volume,
    importance descending, stable; allocation-free) and writes them with
    PbrData.SetLocalLights into the frame uniforms' local-light rows; the
    LocalLights shader feature is ORed into every non-unlit draw only when a
    Begin chose at least one, so a lighting without local lights keeps the
    exact old shader variants and bytes. A casting spotlight's row carries
    its spot shadow layer and normal offset (layer -1 for the others).
    GraphicsFrame either owns its
    encoder (Submit finishes and submits) or borrows one (Submit only closes) -
    the borrowed form is how a WebGpuSkiaTarget's BeginWebGpuPass encoder is
    used; no Skia types anywhere.
  * Per-frame data: queue writes land before the next submit, ahead of the
    frame's recorded commands, so the sprite batch and mesh renderer keep each
    Begin/End's vertices / instances / uniforms in its own region of a growing
    buffer (uniforms in 256-byte dynamic-offset slots), reset when a frame
    with a new Id begins. Growing a buffer mid-frame releases the old one; the
    recorded commands keep it alive.
  * Shaders: the sprite and lit-mesh WGSL sources (Shaders/BuiltInShaders.cs). The sprite
    shader multiplies the vertex colour by mix(1, texture, textured) so shapes
    (textured = 0) never break a texture run; the lit shader is Blinn-Phong
    with per-instance model + inverse-transpose rows, front_facing-flipped
    normals for double-sided materials.
  * Model shader (Shaders/PbrBodyShader.cs, driven by Models/PbrModelRenderPath.cs):
    one WGSL source specialised per feature set by prepended `const` bools
    (skinned, morphed, normal map, unlit, mask, blend, double-sided,
    clearcoat, shader sRGB encode, local lights, shadows, dither fade - the
    last not drawn yet, always false; local lights and shadows only for a
    pair that has some). Bind groups: 0 frame
    (dynamic-offset 2048-byte uniforms + irradiance cube, prefiltered cube,
    BRDF LUT and sampler, then the sun and spot shadow maps (depth 2D arrays)
    and their comparison sampler - 1 x 1 placeholders for a pair without
    shadows; one cached bind group per (EnvironmentMap in use, shadow-map
    set), plus one with 1 x 1
    placeholders for the hemispheric ambient - the shader reads the maps only
    when frame.environment.x = 1; frame.environment = switch, intensity,
    prefiltered mip count, rotation about +Y; the internal
    PbrModelRenderPath.SetEnvironment is a test override with raw textures), 1 material
    (256-byte uniforms, five textures, five samplers; missing textures are the
    context's white texture; a renderer keeps extra groups for texture
    overrides, the last thirty-two combinations per material, and writes
    texture transforms into the uniforms in place), 2 per-pair storage
    (112-byte instance records, matrices = node matrices then joint palettes
    per instance, morph weights minus the baked defaults), 3 per model
    (dynamic-offset draw uniforms, the skin stream read as u32 words, packed
    morph deltas). A pair's work: ModelRenderer queues instances per model;
    the first finishing call (End or EndOpaque) copies poses and looks into
    each model's ModelBucket, ModelDrawPlan works out the upload and the
    draws (allocation-free once warm), the path uploads them once, and
    EndOpaque / EndBlended record the two lists. THE DEFAULT PICTURE IS THE
    ESTABLISHED ONE: the blend list is sorted by the
    rest-pose centre moved by the node, with Array.Sort on the depths as
    before, and a blended double-sided part is one draw; SortBlendedByCurrentPose
    (morph centre shifts computed at load, ModelPrimitive.MorphCenterShifts,
    and the average joint matrix) and TwoPassDoubleSided (a stable sort that
    keeps each back/front pair together) are the WebPlatform behaviours,
    opt-in, and stay so: existing applications keep their picture. The vertex shader reads
    instance data with instance_index (firstInstance selects the batch), so
    no instance vertex buffer is bound. The matrices buffer is declared as
    array<vec4<f32>> and read four columns at a time (load_matrix): the
    Adreno 640 Vulkan driver (Pixel 4 XL) read a runtime-sized storage array
    of bare mat4x4 wrongly (every model drew as garbage); PbrBodyShaderTests
    keeps matrix arrays out of every variant. Normals use the cofactor matrix of the
    final model matrix. Lighting units: radiance = BRDF x light x PI x N.L, so
    intensity 1 lights a white Lambert surface to 1. Image-based ambient:
    irradiance(N) for the diffuse part, prefiltered(R, roughness x mips) x
    (F0 x LUT.r + LUT.g) for the specular part, plus Fdez-Aguera's
    multiple-scattering compensation (white furnaces stay white).
  * Environments (Lighting/): EnvironmentBaker renders full-screen triangles
    into one face (layer) and mip of RGBA16Float six-layer textures: radiance
    mip 0 from the equirectangular panorama (u = 0.5 + atan2(x, -z) / 2PI,
    v = 0.5 - asin(y) / PI, sampled at the lod matching the cube texel) or
    from the analytic sky; the radiance mip chain through GenerateMipmaps;
    irradiance = every texel of one small radiance mip (IrradianceSourceSize)
    weighted by solid angle x cosine and normalised by the weight sum (exact
    for constants, no noise); prefiltered mip m = GGX roughness m / (levels -
    1), filtered importance sampling (Hammersley; each sample reads the
    radiance lod 0.5 log2(sample solid angle / texel solid angle) + 1); mip 0
    samples the radiance at the matching lod. The BRDF LUT (128 x 128
    RG16Float, 4096 samples, height-correlated Smith - the direct-light terms)
    is rendered once per context. Cube layout +X, -X, +Y, -Y, +Z, -Z with
    texel row 0 at the top (EnvironmentShaders.face_direction; the tests carry
    the same table on the CPU). The skybox and tone map are full-screen
    triangles too (skybox at z = 1 with depth LessEqual, no writes).
  * Vertex layouts: reflection over the struct's fields ordered by
    Marshal.OffsetOf, stride Unsafe.SizeOf<T>; Matrix4x4 expands to four
    Float32x4 rows (read by WGSL as columns, so `m * v` = Vector4.Transform).
  * Matrices are System.Numerics row-vector matrices uploaded as-is.
  * Window surfaces: the native treats surface creation / configuration
    failures as fatal, so Configure validates size, format and present mode
    against the capabilities first. Capabilities need the adapter; a wrapped
    context without one falls back to BGRA8Unorm + Fifo.

The sample (samples/WebGpuModelViewer, and samples/WebGpuModelViewer.Android
which links its sources): one WebGpuSkiaDevice (owned route, GRContext on it)
+ GraphicsContext.Wrap(device); each frame is ONE context.BeginFrame(target)
on a zero-copy WebGpuSkiaTarget: the models (LoadModel with one shared
ModelTextureCache, ModelInstance per actor, AnimationPlayer.UpdateAll +
CrossFade routines, ModelRenderer) and the skybox render into an RGBA16Float
HeadlessRenderTarget, the ToneMapper (Khronos PBR Neutral) writes the Skia
target, the sprite-batch HUD follows in the same pass (its text: the Graphics
package's own - Roboto Mono read from Assets/fonts-roboto-mono, one
GlyphAtlas, SpriteBatch.DrawText; the draws are queued and made after the
atlas texture is up to date); SkiaSharp then draws its overlay panel on the
same texture and the panel's text follows in a short BeginFrame(target) frame
of its own (a WebGPU frame on a Skia target flushes SkiaSharp first, so the
text lies on top). Lighting = a procedural sky baked once
(CreateProceduralSky, sun direction = the key light) + the key light;
--environment <file.hdr> swaps in a panorama, --ldr skips the float texture
(models + sky drawn straight into the UNORM target, shader-encoded),
--no-skybox clears to a flat colour. Headless reads the target back
(SKImage.Encode PNG); live wraps the target once (WrapTexture(target)) and
draws it as one full-screen sprite onto the window surface in a second
BeginFrame(target) frame. The ground is a one-quad glTF built in memory with
Gltf2's Schema2 toolkit. Live windows: CodeBrix.Sdl3 window properties ->
NativeWindowSource (x11 / wayland / windows / cocoa via SDL_Metal_CreateView +
GetLayer; Android: the ANativeWindow).

The feature tour (samples/WebGpuGraphicsDemo) uses the same device set-up and
draws each frame as: the scene's 3D picture into an RGBA16Float HDR target
(1 or 4 samples per scene, Depth32Float depth for the water's capture), bloom
when the scene asks, the tone mapper into the zero-copy Skia target - one
BeginFrame(target) frame; then the scene's work between frames (a read-back,
SkiaSharp drawing on the target's canvas); then a second BeginFrame(target)
frame that loads the picture and draws the scene's 2D overlay and the HUD
(atlas text). Every pass is marked with FrameTimer.Pass. Scenes take only the
scene time and step (headless: frame / fps, nothing reads a clock) and plain
input values; a scene that uses the pointer plays a script until the user
acts. Its compositing scenes reference the PUBLISHED
CodeBrix.Imaging.Drawing package: Skia flavour by default (the "Skia canvas"
route needs it); -p:DrawingFlavor=NoSkia builds the fully managed flavour and
leaves that route out (DRAWING_NOSKIA). A published Drawing package depends
on an older CodeBrix.Imaging; NuGet resolves the higher version the Graphics
project pins.

What Jeremy runs on the other machines (from the repository root; add
-p:UseLocalNativeProject=true to each command while the pinned Native is not
yet on nuget.org):
      dotnet build -c Release CodeBrix.WebGpu.slnx
      dotnet test --solution CodeBrix.WebGpu.slnx -c Release
      (or) dotnet tests/CodeBrix.WebGpu.Graphics.Tests/bin/Release/net10.0/CodeBrix.WebGpu.Graphics.Tests.dll
      dotnet run --project samples/WebGpuModelViewer -c Release -- --headless frames --frames 24
      dotnet run --project samples/WebGpuModelViewer -c Release -- --seconds 10
      (either mode also takes --ldr, --no-skybox, --environment <file.hdr>)
      dotnet run --project samples/WebGpuGraphicsDemo -c Release -- --headless demo --scene all
      dotnet run --project samples/WebGpuGraphicsDemo -c Release -- --tour 5
    Windows: Direct3D 12 by default (the Skia device picks it); the live
    window uses the Win32 HWND path. macOS: Metal; the live window uses an SDL
    Metal view's CAMetalLayer. Linux Wayland desktop: add
    -- --video-driver wayland to force the Wayland path.


PROVENANCE / VENDORED SOURCES
=============================

wgpu-native-tools/wgpu-native/ (wgpu-native release, MIT OR Apache-2.0, used
as MIT), its ffi/webgpu-headers/ (BSD-3-Clause) and wgpu-native-tools/wgpu-hal/
(the wgpu-hal 29.0.3 crate, MIT OR Apache-2.0, used as MIT), naga/ (the naga 29.0.3
crate, the same licences) and vendor/ (every other crate) are vendored unmodified;
specs/wgpu.yml is a transcription of wgpu.h; the generator re-implements the
rules of webgpu-headers' Go generator. Details and licence texts:
THIRD-PARTY-NOTICES.txt and LICENSE-WgpuNative.txt.


NOTES
=====

  * No exported function may end the process merely by being called (Rust
    panic = abort). Upstream's unimplemented!() functions
    (wgpu-native/src/unimplemented.rs + lib.rs) are implemented, or made to fail
    as webgpu.h says, by patches 0019 to 0023; wgpuGetProcAddress is exported by
    codebrix-wgpu/src/codebrix.rs over the generated proc_address
    (proc_status.rs). On every bump look for new unimplemented!(), panic!() and
    uses of handle_error_fatal (which no patched function uses any more). A
    function that ends the process on bad input needs an ABORTS note in
    specs/proc-table-notes.txt; none has one, and the test
    no_function_is_marked_as_ending_the_process holds that. What is left are
    arguments no valid program passes; AGENT-README, LIMITS lists them.
  * Device loss (patches/0027): wgpu-core calls device_set_device_lost_closure's
    closure once per device, with its locks held for a real loss. DeviceLoss notes
    it, and report_losses / handle_error make the callback at the end of the
    exported function that found it. A new exported function that can find a loss
    without an error ends with report_losses(context), as the submit and poll
    functions do. The last wgpuDeviceRelease destroys the device (Drop of
    WGPUDeviceImpl: device_destroy, a poll without a time limit, the report with
    a null device, device_drop); this is intended and stays. AGENT-README, DEVICE
    LIFETIME, documents it for applications: a bump or a patch that changes what
    a call does after the release changes that section too. Pending maps are aborted
    by a flag of DeviceLoss (patches/0041), because wgpu-core reports them as mapped
    after it has freed their buffers. wgpu-core's id of the device lives until the
    last render bundle encoder is gone (patches/0042): that is the one child object
    that looks the device up by id. If a bump adds another, let it hold DeviceId too.
    The poll after a loss destroys every texture (release_gpu_resources in wgpu-core);
    the VkImage of a texture whose image was handed out stays, in wgpu-hal's KeptImage,
    until WGPUTextureImpl::handed_out lets go (patches/0043).
    Managed code must treat a null mapped range as a lost device after EVERY map, a
    successful one included: LostDeviceReadbackTests and LostDeviceMappingTests lose
    a device between the callback and the read. EngineProbe.RequestDoomedDevice loses a real device (Vulkan, a
    WGPUInstanceExtras.budgetForDeviceLoss of 0 percent).
  * Subgroups (patches/0033 to 0039): FeatureName.Subgroups is reported because every
    shader the WGSL standard allows with it compiles; keep that true on a bump.
    SubgroupTests runs every function and value on the GPU against results computed
    on the CPU, on Vulkan or Metal, and on Windows on Direct3D 12 as well, with the
    newest Windows SDK's dxcompiler.dll (or CODEBRIX_DXC_PATH). The MSL and HLSL texts
    are in wgpu-native-tools/naga-tests/expected/: read a difference against the
    language's documentation before accepting it (run.sh --update). HLSL has no built-in
    subgroup id; the counting that replaces it can go once shader model 6.10's
    GetGroupWaveIndex / GetGroupWaveCount can be asked for.
  * Surfaces are tested on a hidden Xlib window (SurfaceFailureTests; needs an X
    display). What Android adds - a window that is in use, a rotation, a trip to
    the background - needs a device: samples/WebGpuModelViewer.Android.
  * wgpuDeviceCreateShaderModuleSpirV is passthrough and needs a feature the
    release does not expose; the test pins the reported validation error.
  * samples/WebGpuModelViewer, samples/WebGpuModelViewer.Android and
    samples/WebGpuGraphicsDemo are the samples in the solution (see THE
    GRAPHICS PACKAGE); the Android one also proved the packaged Android
    natives load from the APK's lib/<abi>/ folders. samples/VenusMusicVideo
    is built by its own csproj (--stills / --render with --stand-in-maps
    check its frames without the first-run download).

================================================================================
END OF MAINTAINER-README
================================================================================
