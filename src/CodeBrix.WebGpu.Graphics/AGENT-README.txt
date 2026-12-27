================================================================================
AGENT-README: CodeBrix.WebGpu.Graphics
A Guide for AI Coding Agents — CONSUMING the CodeBrix.WebGpu.Graphics.MitLicenseForever NuGet package
================================================================================

OVERVIEW
========

CodeBrix.WebGpu.Graphics is a small graphics layer over WebGPU. It sits on top
of CodeBrix.WebGpu.Native (the raw, generated WebGPU binding) and wraps the
parts every renderer needs so an application can draw without touching a raw
binding call:

  * a CONTEXT (`GraphicsContext`) that owns - or shares - the instance,
    adapter, device and queue, reports errors, and tracks the lifetime of
    every resource it creates;
  * RESOURCES: buffers, textures, samplers, WGSL shaders, bind-group layouts
    and bind groups;
  * PIPELINE BUILDERS for render and compute pipelines, with vertex layouts
    derived from blittable structs;
  * FRAMES and PASSES (`GraphicsFrame`, `RenderPass`, `ComputePass`);
  * a batched 2D renderer (`SpriteBatch`) and a lit 3D renderer
    (`MeshRenderer`, `Mesh`, `LitMaterial`, `Camera`, `OrbitCamera`), with
    picking rays (`Ray`, `Camera.ScreenToRay`), labels' screen positions
    (`Camera.WorldToScreenPoint`), framing (`Camera.FitDistance`) and an
    orbit controller fed plain values by any toolkit (`OrbitController`);
  * IMAGES: image files decoded by CodeBrix.Imaging into textures (sRGB or
    linear, GPU mipmaps), readback and saving, texture arrays, and animated
    images (`AnimatedTexture`);
  * MODELS: glTF 2.0 files loaded onto the GPU (`Model`), placed any number
    of times (`ModelInstance`, each with its own tint, fade, emissive strength
    and hidden nodes) and drawn in batches (`ModelRenderer`, finishing in two
    halves so a skybox can go between the opaque and the blended parts),
    lit by directional lights and point lights / spotlights (`PointLight`,
    `SpotLight`), with shadows of the sun and of spotlights
    (`SunShadowSettings`, `SpotShadowSettings`; optional sun cascades),
    optional frustum culling (`CullVolume`) against bounds that hold every
    animated pose, and levels of detail that dissolve into each other
    (`LodInstance`, a dither cross-fade, shadows included);
  * ENVIRONMENTS: image-based lighting from HDR panoramas (Radiance .hdr,
    JPEG XL) or a procedural sky (`EnvironmentMap`, baked on the GPU), a sky
    background (`SkyboxRenderer`) and an HDR path with tone mapping
    (`ToneMapper`);
  * EFFECTS: bloom on the HDR path (`BloomRenderer`), soft additive light
    sprites in the 3D scene (`GlowLayer`), GPU-simulated particles drawn
    with the same sprites (`ParticleSystem`), and frame timings that never
    wait for the GPU (`FrameTimer`);
  * WATER: a simulated wave field on the GPU (`WaveField`, with drops,
    wakes, rain, shores and a CPU twin `CpuWaveField`), open-water waves
    that are an exact function of time (`OpenWaterWaves`), and a water
    surface for 3D scenes (`WaterRenderer`, `WaterSurface`) that refracts,
    tints by depth, lays caustics, reflects, glints, takes the sun's shadow
    and local lights, can be shaped by a mask and can flow;
  * TEXT (namespace CodeBrix.WebGpu.Graphics.Text): fonts read from BYTES
    (`Font`; never a system font, no fallback font - a character a font
    lacks is its .notdef glyph and is reported), shaping and measuring,
    glyph outlines and coverage bitmaps (`GlyphRasterizer`), a growing glyph
    atlas that turns strings and paragraphs into quads by a subpixel policy
    (`GlyphAtlas`, drawn with `SpriteBatch.DrawText`), wrapped and aligned
    paragraphs with limits and shrink-to-fit (`Font.LayoutParagraph`,
    `Font.FitParagraph`), and text rendered into a texture for a sign on a
    mesh or a HUD (`GraphicsContext.CreateTextTexture`);
  * PRESENTATION: any texture view (`RenderTargetView`), a headless target
    (`HeadlessRenderTarget`) and a window surface over native window handles
    (`WindowSurface`, `NativeWindowSource`), each with optional 4x
    multisampling (MSAA) that every built-in renderer follows. The library
    creates no windows;
  * the FULL WebGPU feature set in the same style: adapter choice, features
    and limits (`GraphicsCapabilities`), queries and GPU timing
    (`GpuQuerySet`, `GpuTimer`), indirect and multi-draws, render bundles
    (`RenderBundleBuilder`, `GpuRenderBundle`), buffer mapping, texture
    copies, clears and uploads, immediates (push constants), debug groups,
    SPIR-V / GLSL / trusted shaders, explicit pipeline layouts, finished
    command buffers submitted together, task-returning waits, wrappers for
    every raw handle type, native Vulkan / Direct3D 12 / Metal interop and
    engine diagnostics (see ADVANCED API REFERENCE).

Every raw handle stays reachable (`Handle` properties, `GraphicsContext.Device`,
`RenderPass.Handle`, `GraphicsFrame.Encoder`), so raw CodeBrix.WebGpu.Native
calls can be mixed in where the wrapper stops.

The package depends on CodeBrix.WebGpu.Native, CodeBrix.Imaging (image
decoding/encoding, Apache-2.0) and CodeBrix.Graphics3D.Gltf2 (glTF reading).
It does not reference SkiaSharp or CodeBrix.WebGpu.Skia; it shares a device
and a texture with them through the sharing contracts of CodeBrix.WebGpu.Native
(see SHARING A DEVICE WITH CODEBRIX.WEBGPU.SKIA).


INSTALLATION
============

  Package id:   CodeBrix.WebGpu.Graphics.MitLicenseForever
  Install:      dotnet add package CodeBrix.WebGpu.Graphics.MitLicenseForever
  Namespace:    CodeBrix.WebGpu.Graphics
  Target:       net10.0 (any OS the native package supports: Windows x64/ARM64,
                macOS Intel/Apple Silicon, Linux x64/ARM64/RISC-V 64,
                Android ARM64/x64)
  Brings:       CodeBrix.WebGpu.Native.MitLicenseForever (with the WebGPU
                natives for every platform),
                CodeBrix.Imaging.ApacheLicenseForever (fully managed, Apache-2.0)
                and CodeBrix.Graphics3D.Gltf2.MitLicenseForever. Nothing else.
  csproj:       nothing special for the wrapper API. Add
                <AllowUnsafeBlocks>true</AllowUnsafeBlocks> only if you also
                make raw CodeBrix.WebGpu.Native calls with pointers.
  Maths:        System.Numerics only - Vector2/3/4, Matrix3x2, Matrix4x4,
                Quaternion - plus System.Drawing.RectangleF for 2D rectangles.

  Name clash to know about: inside a namespace that starts with
  `CodeBrix.WebGpu`, the identifier `WebGpu` resolves to the NAMESPACE, not the
  static binding class. Write `Native.WebGpu.Foo(...)` there.
  More clashes: `using CodeBrix.Imaging;` together with `using System.Drawing;`
  makes RectangleF / PointF / Color ambiguous (alias the one you mean:
  `using RectangleF = System.Drawing.RectangleF;`), and
  `CodeBrix.Graphics3D.Gltf2.Schema2` has its own Mesh, Material, Image, Texture
  and Buffer types - you rarely need it (LoadModel hides it); alias it if you do.


KEY NAMESPACES / USINGS
=======================

  using CodeBrix.WebGpu.Graphics;   // everything in this package
  using CodeBrix.WebGpu.Native;     // enums and handle structs the API uses:
                                    // TextureFormat, BufferUsage, TextureUsage,
                                    // ShaderStage, VertexFormat, PresentMode,
                                    // Device, Queue, TextureView, CommandEncoder ...
  using System.Numerics;            // vectors and matrices
  using System.Drawing;             // RectangleF for the sprite batch
  using CodeBrix.Imaging;           // only when you pass or receive Imaging images
  using CodeBrix.Imaging.PixelFormats;  // Rgba32 (Image<Rgba32> from ToImage)
  using CodeBrix.WebGpu.Graphics.Text;  // fonts, shaping, the glyph atlas,
                                    // paragraphs, text textures (see TEXT)

  Text names to know about: CodeBrix.WebGpu.Graphics.Text has its own Font,
  FontMetrics, ShapedGlyph and TextMetrics; CodeBrix.Imaging.Fonts has types
  of the same names. Importing both namespaces makes those names ambiguous:
  alias the one you mean (`using Font = CodeBrix.WebGpu.Graphics.Text.Font;`).
  The text types are in their own namespace so that code importing
  CodeBrix.WebGpu.Graphics and CodeBrix.Imaging.Fonts together stays as it was.


CORE API REFERENCE
==================

GraphicsContext : IDisposable, IWebGpuDeviceSource   (not thread-safe; one thread)
-------------------------------------------------------------------------------
  static Create() / Create(GraphicsContextOptions)   -> throws GraphicsException
  static TryCreate(options, out context, out reason) -> bool, never throws
  static Wrap(Device, Queue, Instance = default, Adapter = default)
        Shares a device another library created. Takes its OWN reference on
        each handle (dispose order does not matter) and installs no callbacks.
        Pass the instance to create window surfaces; pass the adapter so the
        surface can read its capabilities.
  static Wrap(IWebGpuDeviceSource)   the same in one call, from a device
        owner such as WebGpuSkiaDevice (see SHARING A DEVICE ...)
  Instance, Adapter, Device, Queue      raw handles
  Backend (BackendType), AdapterName, Limits, IsWrapped, IsDisposed
  HasUncapturedErrorHandler             (IWebGpuDeviceSource)
  IsLost, LostReason
  event Action<GraphicsError> UncapturedError   raised from Poll / Submit
  event Action<string> DeviceLost               raised once, from Poll / Submit
  TakeErrors()          -> GraphicsError[] (queued errors nobody listened to)
  Poll(bool wait = false), WaitIdle()
  LiveResourceCount, GetLiveResources()  (oldest first)
  BeginFrame()                      frame with its own encoder (submits it)
  BeginFrame(CommandEncoder)        frame on someone else's encoder
  BeginFrame(IWebGpuTextureTarget, GpuTexture depth = null)
                                    frame inside a shared texture target's
                                    pass; Submit ends the pass
  HasUncapturedErrorHandler         false = uncaptured errors are only logged
  Dispose()     releases every tracked resource still alive (newest first),
                then queue, device, adapter, instance (only its references
                for a wrapped device). The last reference of a device
                DESTROYS it: see LIMITS, AFTER DISPOSE

  Resource factories (all tracked; all validate inside an error scope and
  throw GraphicsException carrying WebGPU's validation message):
    CreateBuffer(ulong size, BufferUsage, label)      size rounded up to 4;
                CopySrc|CopyDst added unless a Map usage is given
    CreateBuffer<T>(ReadOnlySpan<T> data, BufferUsage, label)
    CreateVertexBuffer<T>(ReadOnlySpan<T>), CreateIndexBuffer(ushort/uint span)
    CreateUniformBuffer(ulong size)                   rounded up to 16
    CreateUniformBufferFrom<T>(in T value)            one struct, size rounded to 16
    CreateStorageBuffer<T>(ReadOnlySpan<T>), CreateStorageBuffer(ulong size)
    CreateTexture2D(w, h, TextureFormat, TextureUsage, mipLevelCount = 1, label)
    CreateTextureFromRgba(w, h, ReadOnlySpan<byte> rgba, mipmaps = false, srgb = false)
    CreateRenderTexture(w, h, format = RGBA8Unorm)    render + sample + copy
    CreateDepthTexture(w, h, format = Depth32Float)
    WrapTexture(Texture, TextureView, TextureFormat, w, h)  another owner's texture
    WrapTexture(IWebGpuTextureTarget, label)  a shared texture target's texture
    CreateSampler(SamplerDescription = LinearClamp)
    CreateShader(string wgsl, label)                  throws ShaderCompilationException
    TryCreateShader(wgsl, label, out GpuShader, out string diagnostics)
    CreateBindGroupLayout([label,] params BindingLayoutEntry[])
    CreateBindGroup(layout, [label,] params BindingEntry[])
    CreateRenderPipeline(GpuShader) -> RenderPipelineBuilder
    CreateComputePipeline(GpuShader) -> ComputePipelineBuilder
    CreateMesh(MeshData) / CreateMesh(ReadOnlySpan<MeshVertex>, ReadOnlySpan<uint>)
    CreateSpriteBatch(), CreateMeshRenderer()
    CreateHeadlessTarget(w, h, format = RGBA8Unorm, withDepth = true, depthFormat = Depth32Float)
    CreateHeadlessTargetWithSamples(w, h, sampleCount, format = RGBA8Unorm,
                withDepth = true, depthFormat = Depth32Float)   1 or 4 samples
                (see MULTISAMPLING)
    CreateMultisampledTexture(w, h, format, sampleCount = 4, label)
                a 4-sample render attachment (depth formats also a texture
                binding); never copied or read back - passes resolve it
    CreateWindowSurface(NativeWindowSource)

GraphicsContextOptions
  Backend (GraphicsBackend: Default, Vulkan, Direct3D12, Metal, OpenGL)
  PowerPreference (default HighPerformance), ForceFallbackAdapter
  CompatibleWindow (NativeWindowSource: ask for an adapter that can present to
                    it; pass the SAME object to CreateWindowSurface)
  Label
  AdapterSelector (Func<GraphicsAdapterInfo, bool>: the first enumerated
                   adapter it accepts is used instead of the power request)
  RequiredFeatures (IList<FeatureName>), RequiredNativeFeatures
                   (IList<NativeFeature>), RequestAllAdapterFeatures
                   (every adapter feature except the experimental ones)
  RequiredLimits (Limits?: start from GraphicsLimits.Undefined()),
  RequestAdapterLimits (the adapter's own limits, e.g. MaxImmediateSize)
  InstanceFlags (InstanceFlag; default Empty)

GraphicsResource (abstract; every Gpu*, Mesh, LitMaterial, SpriteBatch,
MeshRenderer, HeadlessRenderTarget and WindowSurface derives from it)
  Context, Label, IsDisposed, Dispose()  (safe to call twice)

GpuBuffer
  Handle, Size, Usage
  Write<T>(ReadOnlySpan<T> / T[] data, ulong byteOffset = 0)   queue write
  WriteValue<T>(in T value, ulong byteOffset = 0)
  Read<T>(Span<T> destination, ulong byteOffset = 0)  waits for the GPU
  Read<T>(int count = -1) -> T[]

GpuTexture
  Handle, View (default view), Width, Height, Format, MipLevelCount, Usage,
  IsWrapped, AsRenderTarget()
  Write(ReadOnlySpan<byte>)     level 0 in the texture's byte order; for RGBA8
                                or BGRA8 with mips, the other levels are
                                generated on the CPU (2 x 2 box filter)
  Write<T>(ReadOnlySpan<T>)     same, from packed pixels (for example uint)
  WriteRgba(ReadOnlySpan<byte>) RGBA input, swapped to BGRA when needed
  WriteMipLevel(level, bytes)
  ReadPixels(Span<byte>, mipLevel = 0) / ReadPixels() / ReadRgba()
                                needs CopySrc; colour formats and Depth32Float;
                                the rows are copied out of the mapped staging
                                buffer with the C runtime's memcpy (see
                                "Read-back copies" in ADVANCED API REFERENCE)
  static FullMipChainLength(w, h)
  (images, layer views and saving: see IMAGES AND TEXTURES below)

GpuSampler (Handle, AddressMode, MagFilter, MinFilter, IsComparison)
SamplerDescription: AddressMode, AddressModeU / AddressModeV (null = use
  AddressMode), MagFilter, MinFilter, MipmapFilter, MaxLod (default 32; 0 =
  top level only), Compare, MaxAnisotropy, Label; presets LinearClamp,
  LinearRepeat, NearestClamp, NearestRepeat
GpuShader (Handle, Source)
GpuBindGroupLayout (Handle, Entries), GpuBindGroup (Handle, Layout)
BindingLayoutEntry factories:
  Uniform(binding, ShaderStage, hasDynamicOffset = false, minBindingSize = 0)
  Storage(binding, ShaderStage, readOnly = false, hasDynamicOffset = false)
  Texture(binding, ShaderStage, sampleType = Float, viewDimension = 2D, multisampled = false)
  Sampler(binding, ShaderStage, type = Filtering)
  StorageTexture(binding, ShaderStage, TextureFormat, access = WriteOnly, viewDimension = 2D)
BindingEntry factories:
  ForBuffer(binding, GpuBuffer, offset = 0, size = whole)   (for a dynamic
            offset binding pass the size of ONE element)
  ForTexture(binding, GpuTexture), ForTextureView(binding, TextureView),
  ForSampler(binding, GpuSampler)

Pipelines
---------
RenderPipelineBuilder (defaults: entry points vs_main / fs_main, triangle
list, counter-clockwise front faces, no culling, no depth, 1 sample,
automatic layout derived from the shader)
  WithVertexEntry(name, shader = null), WithFragmentEntry(name, shader = null),
  WithoutFragment()   (no fragment stage). A DEPTH-ONLY pipeline may also
        keep a fragment stage (one that discards, for alpha-tested shadow
        casters): WithDepth and no WithColorTarget. Build throws
        InvalidOperationException only for a fragment stage with neither a
        colour target nor depth. Draw it in a pass on a depth-only target
        (RenderTargetView.FromDepth).
  WithVertexBuffer(VertexLayout) / WithVertexBuffer<T>(stepMode, firstLocation)
  WithColorTarget(TextureFormat, BlendPreset = Opaque, ColorWriteMask = All)
  WithDepth(TextureFormat, DepthPreset = ReadWrite, bias = 0, slopeScale = 0)
  WithCulling(CullPreset, FrontFace = CCW), WithTopology(PrimitiveTopology)
  WithSampleCount(n)  pass.Target.SampleCount for the target it draws into
        (1, the default, or 4 on the library's own targets); any other
        positive count is passed on and WebGPU validates it at Build; a
        count below 1 throws ArgumentOutOfRangeException
  WithBindGroupLayouts(params GpuBindGroupLayout[])
  WithLabel(text), Build() -> GpuRenderPipeline
GpuRenderPipeline: Handle, ColorFormats, DepthFormat, GetBindGroupLayout(i)
ComputePipelineBuilder: WithEntry(name = "main"), WithBindGroupLayouts,
  WithLabel, Build() -> GpuComputePipeline (Handle, GetBindGroupLayout(i))
BlendPreset: Opaque, AlphaBlend (straight alpha), PremultipliedAlpha,
  Additive (src x a + dst), Multiply (src x dst),
  PremultipliedAdditive (src + dst, alpha too: for a PREMULTIPLIED source -
    Additive would multiply by alpha a second time),
  PremultipliedMultiply (src x dst + dst x (1 - a), alpha kept: where a
    premultiplied source is transparent the pixel below stays; plain Multiply
    would turn it black)
DepthPreset: None (declares the format, compare Always, no writes),
  ReadWrite (Less), ReadWriteLessEqual, ReadOnly (LessEqual, no writes)
CullPreset: None, Back, Front

Vertex layouts (pure data, no GPU)
----------------------------------
VertexLayout.FromStruct<T>(stepMode = Vertex, firstLocation = 0)
  stride = sizeof(T); attributes from the fields in memory order.
  Inferred formats: float Float32, Vector2 Float32x2, Vector3 Float32x3,
  Vector4/Quaternion Float32x4, int Sint32, uint Uint32, Matrix4x4 = FOUR
  Float32x4 attributes on consecutive locations.
  [VertexElement(location)] / [VertexElement(location, VertexFormat)] on a
  field: when ANY field is marked, unmarked fields are skipped (padding).
  firstLocation is added to every location (instance buffers continue after
  the vertex buffer's locations).
VertexLayout.Describe(stepMode, firstLocation).Add(format).Add(format, location)
  .Skip(bytes).Build(stride = 0)
VertexLayout: ArrayStride, StepMode, Elements (VertexElement: Location,
  Format, Offset), NextLocation
VertexFormats.SizeOf(VertexFormat), TextureFormats.BytesPerPixel / IsDepth /
  IsBgra8 / IsRgba8Family

Matrices: a Matrix4x4 uploaded as-is (uniform or vertex attribute rows) is
read by WGSL as its transpose, so `m * v` in WGSL equals
`Vector4.Transform(v, m)` in C#. Build world * view * projection in C# with
System.Numerics as usual and multiply on the LEFT in WGSL.

Frames and passes
-----------------
GraphicsFrame : IDisposable
  Context, Encoder, OwnsEncoder, Id (unique), IsSubmitted
  TextureTarget, Target (frames from BeginFrame(IWebGpuTextureTarget, depth))
  BeginRenderPass(RenderTargetView, Color4? clearColor, float? clearDepth = 1)
        clearColor null = keep (load) the colour; clearDepth null = load depth.
        A DEPTH-ONLY target (RenderTargetView.FromDepth) gets a pass with no
        colour attachment (clearColor is ignored) - a shadow map, a depth
        pre-pass; its pipelines have no colour target
  BeginRenderPass(Color4? clearColor, float? clearDepth = 1)
        into frame.Target (throws for a frame without a texture target)
  BeginComputePass()
  CopyBuffer(source, sourceOffset, destination, destinationOffset, size)
  Submit()   owned encoder: finish + submit; borrowed: only closes the frame;
             texture target: ends the target's pass (the target submits).
             Then raises the context's queued events. The finished commands
             are validated first: invalid ones throw GraphicsException (with
             WebGPU's message) and are never submitted.
  Dispose()  abandons an unsubmitted owned encoder
  (more frame commands: see ADVANCED API REFERENCE)
RenderPass : IDisposable  (Frame, Target, Handle, IsEnded)
  SetPipeline, SetBindGroup(index, group [, dynamicOffsets]),
  SetVertexBuffer(slot, buffer, offset, size), SetIndexBuffer(buffer,
  IndexFormat, offset, size), Draw, DrawIndexed, SetViewport,
  SetScissorRect, End() / Dispose()
  Viewport   RenderPassViewport? (X, Y, Width, Height, MinDepth, MaxDepth,
             Rectangle): the last SetViewport, null when none was set (a
             viewport set on Handle directly is not seen)
  SetPipeline CHECKS the pipeline against the target when the library knows
             the target's formats (the views of HeadlessRenderTarget,
             WindowSurface, shared texture targets, WithResolve): colour
             format, depth format and sample count must equal the target's
             (WebGPU's rule) or it throws GraphicsException saying what
             differs - instead of Submit failing later. Not checked: wrapped
             pipelines or passes, and views made with the RenderTargetView
             constructor (taken on trust). TrySetPipeline(pipeline, out string
             mismatch) -> bool does the same without throwing.
ComputePass : IDisposable  SetPipeline, SetBindGroup, Dispatch(x, y, z), End()

2D: SpriteBatch : GraphicsResource
----------------------------------
  new SpriteBatch(context, initialQuadCapacity = 2048)   (or CreateSpriteBatch)
  Begin(RenderPass, Matrix3x2? transform = null, BlendPreset = AlphaBlend)
        pixel coordinates: origin top-left of the pass target, y down
  Draw(texture, RectangleF destination, Color4 tint)
  Draw(texture, RectangleF destination, RectangleF sourceTexels, Color4 tint)
  Draw(texture, Vector2 position, RectangleF source, Color4 tint,
       float rotation, Vector2 origin, Vector2 scale)
  FillRectangle, DrawRectangle(rect, color, thickness), DrawLine(a, b, color,
  thickness), FillTriangle, FillQuad, FillCircle(center, radius, color,
  segments = auto), DrawCircle(center, radius, color, thickness, segments)
  PushTransform(Matrix3x2) / PopTransform(), Transform
  UseNearestFiltering (default false)
  End()  uploads and records ONE DrawIndexed per run of the same texture;
         shapes never break a run (they reuse the current texture with a
         "flat colour" weight). LastDrawCallCount, LastQuadCount.
  Forget(GpuTexture)  drop a cached bind group early
  DrawText(atlasTexture, TextQuads quads, Vector2 origin, Color4 tint
       [, int firstQuad, int quadCount])   laid-out text out of a glyph
        atlas's texture, every quad 1:1 at origin + its place (see TEXT);
        crisp when origin is on a whole pixel and no scaling transform is set

3D
--
MeshVertex (48 bytes): Position, Normal, TexCoord, Color (Vector4)
MeshData(MeshVertex[], uint[] indices): GetBounds, Transformed(Matrix4x4),
  static Combine(parts)
MeshShapes: Cube(size, color?), Box(Vector3 size, color?), Plane(width,
  depth, color?, uvRepeat), Sphere(radius, segments, rings, color?)
  (counter-clockwise front faces, outward normals)
Mesh : GraphicsResource  VertexBuffer, IndexBuffer (32-bit), VertexCount,
  IndexCount, BoundsMin, BoundsMax
Camera: Position, Target, Up, Projection (Perspective / Orthographic),
  FieldOfView (radians, vertical), OrthographicHeight, NearPlane, FarPlane,
  ViewMatrix, Forward, GetProjectionMatrix(aspect),
  GetViewProjectionMatrix(aspect), WorldToScreen(world, w, h),
  WorldToScreenPoint(world, w, h) -> ScreenPoint, ScreenToRay(x, y, w, h)
  -> Ray, FitDistance(radius, aspect), FitOrthographicHeight(radius,
  aspect) (see PICKING, LABELS AND FRAMING)
  Right-handed, y up, depth range 0..1.
  IsDegenerate: Position == Target, a zero Up, or looking along Up - the
  camera has no view; ViewMatrix is then the identity and Forward zero when
  Position == Target (never NaN). Valid cameras are unaffected.
OrbitCamera: Target, Yaw, Pitch (clamped), Distance (>= MinDistance),
  Position, Rotate(dYaw, dPitch), Zoom(factor), Apply(Camera),
  static OrbitPosition(target, distance, yaw, pitch)
  (driven by drags, wheel, pinch and time: OrbitController, see THE ORBIT
  CONTROLLER)
SceneLighting: LightDirection (the direction the key light TRAVELS),
  LightColor, LightIntensity (0 = off), AdditionalLights (List of
  DirectionalLight(direction, color, intensity); model renderer only; up to
  SceneLighting.MaxDirectionalLights = 8 lights in total), LocalLights
  (List of LocalLight - PointLight / SpotLight; model renderer only; see
  LOCAL LIGHTS), Exposure (model renderer and skybox: scales everything
  they output).
  Model ambient: Ambient (AmbientLighting.Environment = DEFAULT: image-based
  light from Environment, or gpu.DefaultEnvironment (a procedural sky) when
  Environment is null; AmbientLighting.Hemisphere: the AmbientColor /
  AmbientGroundColor gradient around AmbientUp, no environment textures),
  Environment (EnvironmentMap, not owned), EnvironmentIntensity (1),
  EnvironmentRotation (radians about +Y; a positive angle turns the
  panorama's centre from -Z towards -X; per frame is free).
  AmbientColor (mesh renderer: flat ambient; model renderer: sky colour of
  the hemispheric ambient - Hemisphere mode only), AmbientGroundColor
  (Color4?, null = same as AmbientColor), AmbientUp (+Y).
  Units (model renderer): intensity 1 makes a white matte surface facing the
  light show white; an ambient grey g (or a uniform environment of radiance
  g) makes it show g.
MeshRenderer : GraphicsResource
  new MeshRenderer(context)  (or CreateMeshRenderer)
  CreateMaterial(Color4 baseColor, GpuTexture texture = null,
                 bool doubleSided = false, string label = null,
                 GpuSampler sampler = null)  -> LitMaterial
  Begin(RenderPass, Camera, SceneLighting = null)
  Draw(Mesh, LitMaterial, Matrix4x4 world)
  DrawInstanced(Mesh, LitMaterial, ReadOnlySpan<Matrix4x4> worlds)
  End()  opaque draws first, then translucent ones (alpha-blended, depth
         read-only); consecutive draws of the same mesh + material become one
         instanced DrawIndexed (split where the winding changes: a mirroring
         world matrix - negative determinant - draws with clockwise front
         faces). LastDrawCallCount, LastInstanceCount.
  Depth testing happens when the pass target has a depth view.
LitMaterial : GraphicsResource  BaseColor, Shininess, SpecularStrength,
  Unlit, DoubleSided, BaseColorTexture, Sampler,
  AlphaMode (MaterialAlphaMode: Auto (default: blend when BaseColor alpha < 1),
             Opaque (alpha written as 1), Mask (discard below AlphaCutoff,
             default 0.5), Blend (always blended)),
  TextureTransform (Matrix3x2 applied to the texture coordinate:
             Vector2.Transform(uv, m); default identity),
  IsTranslucent (Blend, or Auto with alpha < 1)
  Shading: Blinn-Phong - albedo * (ambient + diffuse * light) + specular.
Color4 (straight alpha floats): R, G, B, A, named colours, FromBytes,
  FromHex("#RRGGBB[AA]"), WithAlpha, Lerp, ToVector4, ToPackedRgba, *, ==

Images and textures (decoded by CodeBrix.Imaging)
-------------------------------------------------
GraphicsContext
  CreateTextureFromFile(path, TextureLoadOptions = null)
  CreateTextureFromStream(stream, options = null)
  CreateTextureFromEncoded(ReadOnlySpan<byte> fileBytes, options = null)
  CreateTextureFromImage(CodeBrix.Imaging.Image, options = null)
        format detected from the content: PNG, JPEG, JPEG XL, GIF, BMP, TGA,
        TIFF, PBM, still WebP (an animation gives its first frame). JPEG XL
        is decoded to sRGB: wide-gamut and linear-light files are converted,
        HDR (PQ / HLG) files are tone mapped for an SDR display, float
        values above 1 clip (for HDR light use CreateEnvironment, which keeps
        the range). Pixels become RGBA8 and are uploaded
        straight from the decoded memory (an Image<Rgba32> you pass uploads
        without a copy; other pixel types are converted). Your image is never
        modified or disposed. Undecodable input -> InvalidDataException.
        Usage: TextureBinding | CopyDst | CopySrc (+ RenderAttachment with
        mipmaps) | options.ExtraUsage.
  GenerateMipmaps(GpuTexture)   fills levels 1+ of every layer on the GPU
        (needs TextureBinding + RenderAttachment and a renderable, filterable
        colour format; sRGB formats filter in linear light); submits its own
        frame
  CreateTextureArray(w, h, layers, format, usage, mipLevelCount = 1, label)
        default View is a 2D-array view when layers > 1
TextureLoadOptions (static Default, static Data)
  Mipmaps (true), ColorSpace (TextureColorSpace.Srgb -> RGBA8UnormSrgb:
  sampling returns linear values; Linear -> RGBA8Unorm: normal maps,
  metallic-roughness, masks, or colours you sample "as stored"),
  PremultiplyAlpha (false; multiplies the stored 8-bit values), ExtraUsage,
  Label (default: the file name)
GpuTexture
  ToImage(mipLevel = 0, layer = 0) -> Image<Rgba32> (RGBA8/BGRA8 textures,
        sRGB included - the stored bytes; needs CopySrc; dispose the image)
  SaveAsPng(path), SaveAs(path) (format from the extension: .png .jpg .jpeg
        .jxl .bmp .gif .tga .tif .tiff .webp .pbm; .jxl is lossy at Imaging's
        default distance - for lossless: using var image = texture.ToImage();
        image.SaveAsJxl(path, new JxlEncoder { Lossless = true });),
        SaveAs(Stream, IImageFormat)
  CreateLayerView(layer, label = null) -> GpuTexture: a 2D view of one array
        layer (all mips) usable anywhere a 2D texture is (SpriteBatch,
        materials, BindingEntry.ForTexture); own reference; IsWrapped = true
  ViewLayer   the layer a layer view addresses: Write / WriteMipLevel /
        ReadPixels / ToImage use it; TextureRegion always addresses the whole
        texture
HeadlessRenderTarget: ToImage(), SaveAsPng(path), SaveAs(path)

Animated textures
-----------------
GraphicsContext
  CreateAnimatedTexture(path | Stream | Image, AnimatedTextureOptions = null)
        every frame of an animated GIF or JPEG XL (or any multi-frame Imaging
        image); GIF delays are honoured (0 or 1 hundredths -> 100 ms, as
        browsers do) and so are JPEG XL frame durations (ticks at the file's
        ticks-per-second rate; a zero duration -> DefaultFrameDuration).
        Animated WebP and APNG are not animated by CodeBrix.Imaging (see
        LIMITS)
  CreateAnimatedTexture(IReadOnlyList<Image> frames, options = null)
        equally sized frames (each image's first frame, copied)
AnimatedTextureOptions: LoopMode (AnimationLoopMode.Loop | PingPong | Once),
  ColorSpace (Srgb), Mipmaps (false), PremultiplyAlpha, DefaultFrameDuration
  (100 ms, for sources without timing), FrameDurations (TimeSpan[] override;
  a short array repeats its last value), MaxArrayBytes (256 MiB),
  Storage (null = choose; AnimatedTextureStorage.TextureArray | Streaming),
  StreamingSlots (3), Label
AnimatedTexture : GraphicsResource
  FrameCount, Width, Height, Format, Storage, ArrayTexture, LoopMode (settable),
  TotalDuration, GetFrameDuration(i)
  GetFrameIndex(TimeSpan elapsed)            no allocation
  GetFrameTexture(TimeSpan elapsed) -> GpuTexture (a 2D layer view owned by
        the animated texture; do not dispose it), GetFrameTextureAt(i)
  GetLayer(TimeSpan elapsed) -> layer of ArrayTexture (for your own shaders)
  Storage: TextureArray = one layer per frame, uploaded once (free to draw);
  chosen unless frames x w x h x 4 (x 4/3 with mips) > MaxArrayBytes or the
  frame count > the device's MaxTextureArrayLayers. Streaming = decoded frames
  kept in memory, the needed frame uploaded into the next of StreamingSlots
  ring layers when it is not resident (a queue write, no allocation; no
  mipmaps). Do not show more distinct frames than slots in one frame.
SpriteBatch.Draw(AnimatedTexture, TimeSpan elapsed, RectangleF dest, Color4 tint)
SpriteBatch.Draw(AnimatedTexture, TimeSpan elapsed, Vector2 position, Color4
  tint, float rotation, Vector2 origin, Vector2 scale)

Models (glTF 2.0, read by CodeBrix.Graphics3D.Gltf2)
---------------------------------------------------
GraphicsContext
  LoadModel(path, ModelLoadOptions = null)    .glb, or .gltf + its files
  LoadModel(Stream, baseDirectory = null, options = null)
        baseDirectory resolves a .gltf's external .bin / image files
  CreateModelRenderer()
  Errors: FileNotFoundException; InvalidDataException("The glTF model ...
  could not be read: <the reader's reason>"); GraphicsException from WebGPU.
ModelLoadOptions: LoadTextures (true), Mipmaps (true), ColorTexturesSrgb
  (true: base colour + emissive sRGB; data maps always linear),
  GenerateTangents (true), DecodeTexturesInParallel (true), Validation
  (ModelValidation.TryFix (default): a file that fails validation is read
  again WITHOUT validation and the reason becomes a Warning; Strict: fail;
  Skip: never validate), TextureCache (ModelTextureCache: external image
  files shared between models - e.g. a kit's colormap.png - decoded once;
  the cache owns them, dispose it after the models), MaxTextureSize (0 = no
  limit, the default; a larger image is halved on both sides until both fit,
  resampled by CodeBrix.Imaging's default resize filter - textures sit on the
  GPU as RGBA8, so this is the lever on a model's memory), ShareVertexData
  (false, the default, copies every primitive's vertices; true stores ONE copy
  for primitives that name the same accessors - one mesh with two materials -
  and never shares a primitive whose normals or tangents are generated; the
  picture is the same), Label
Model : GraphicsResource   shared by any number of instances
  Name, SourcePath, Warnings (what was skipped, approximated or not validated)
  VertexBuffer (ModelVertex, ALL primitives), IndexBuffer, IndexFormat
  (Uint16 when every primitive has <= 65536 vertices, else Uint32; 8-bit
  indices are widened), SkinBuffer (ModelSkinVertex, or null), VertexCount,
  IndexCount, TriangleCount, BoundsMin/BoundsMax/BoundsCenter (rest pose),
  CullingBoundsMin/CullingBoundsMax (the rest bounds grown to hold every
  pose the model's clips reach - see FRUSTUM CULLING)
  Meshes (ModelMesh: Index, Name, Primitives, DefaultMorphWeights,
          MorphTargetCount)
  Materials (ModelMaterial), DefaultMaterial (Index -1)
  Nodes (ModelNode), RootNodes (the default scene, else the first)
  Skins (ModelSkin), Animations (ModelAnimation), Textures, Samplers
  CreateInstance() / CreateInstance(Matrix4x4 world), FindAnimation(name),
  FindNode(name)
  Facts: HasBlendedParts, HasOpaqueParts (by the materials of the parts it
  draws), AnimationNames, NodeNames (in clip / node order; null for an
  unnamed one), AnimatedNodes (the nodes any clip moves, node order)
  CHANGING A LOADED MODEL - right after loading, BEFORE it is first drawn (a
  renderer reads the materials once, when it first meets the model; after
  that every change throws InvalidOperationException):
    model.Materials[i].BaseColorFactor = ...  (any factor, AlphaMode,
        AlphaCutoff, DoubleSided, Unlit, ..., EmissiveVertexColor - the
        emissive multiplied by the vertex colour, so one material carries
        many lamp colours); DefaultMaterial likewise
    SetMaterialTexture(material, ModelTextureKind, GpuTexture)  material
        index, -1 for DefaultMaterial; ModelTextureKind BaseColor /
        MetallicRoughness / Normal / Occlusion / Emissive. The slot's sampler,
        texture coordinates and transform stay (an empty slot samples linear,
        repeat). The texture joins Textures but is NOT owned: dispose it after
        the model. Base colour and emissive want sRGB textures, the others
        linear; a normal texture turns normal mapping on; an ORM texture goes
        into both MetallicRoughness and Occlusion.
  Animated textures while drawing live on the RENDERER (ModelRenderer
  SetMaterialTextureTransform / SetMaterialTextureOverride), so the model
  stays shared.
ModelPrimitive: Material, FirstIndex, IndexCount, BaseVertex, VertexCount,
  SkinBaseVertex (-1 = not skinned), IsSkinned, BoundsMin/Max, HasVertexColors,
  HasTexCoord1, HasTangents, TangentsGenerated, NormalsGenerated, MorphTargets
  (ModelMorphTarget: PositionDeltas, NormalDeltas, TangentDeltas - one per
  vertex; the vertex buffer holds the shape WITH the mesh's default weights
  applied, so apply (weight - default) * delta), TriangleCount
  Draw it yourself: SetVertexBuffer(0, model.VertexBuffer);
  SetIndexBuffer(model.IndexBuffer, model.IndexFormat);
  DrawIndexed(p.IndexCount, n, p.FirstIndex, p.BaseVertex)
ModelVertex (64 bytes): Position (0), Normal (12), Tangent (24, w =
  handedness), TexCoord0 (40), TexCoord1 (48), ColorR/G/B/A (56, Unorm16x4;
  Color property as Vector4). ModelSkinVertex (24): Joint0..3 (Uint16x4),
  Weights (Vector4, normalised)
ModelMaterial: Index, Name, BaseColorFactor, BaseColorTexture, MetallicFactor,
  RoughnessFactor, MetallicRoughnessTexture, NormalTexture, NormalScale,
  OcclusionTexture, OcclusionStrength, EmissiveFactor, EmissiveStrength,
  EmissiveTexture, AlphaMode (MaterialAlphaMode Opaque/Mask/Blend),
  AlphaCutoff, DoubleSided, Unlit, IndexOfRefraction, ClearCoatFactor,
  ClearCoatRoughness, SpecularFactor, SpecularColor, TransmissionFactor,
  EmissiveVertexColor, ApproximatedFeatures, IsTranslucent,
  GetTextureSlot(ModelTextureKind). Factors and flags have setters that work
  until the model is first drawn (see CHANGING A LOADED MODEL).
ModelTextureSlot (struct): Texture (null when absent or undecodable),
  Sampler, TexCoord (0/1; the KHR_texture_transform texCoord override is
  applied), Transform (Matrix3x2, identity when none), HasTransform,
  TextureIndex (-1 for none, also for a texture put by SetMaterialTexture into
  a slot the file left empty), IsPresent
ModelNode: Index, Name, Parent (-1 root), Children, MeshIndex, SkinIndex,
  DefaultTransform (NodeTransform), HasFixedMatrix + LocalMatrix (a matrix that
  does not decompose into TRS), DefaultMorphWeights, InScene,
  ExtrasJson (the node's glTF "extras" as compact JSON text, object members in
  ordinal order; null without extras or for "extras": null; any JSON kind),
  ParseExtras() -> JsonNode (a new, detached value parsed from ExtrasJson on
  every call; null without extras) - game data a file carries per node
NodeTransform (struct): Translation, Rotation, Scale, Identity, ToMatrix()
ModelSkin: Joints (node indices), InverseBindMatrices, Skeleton, JointCount
ModelAnimation: Index, Name, Duration (s; the last key time of any
  channel), Channels  (shared immutable clip data; play it per instance with
  ModelInstance.Animation - see "Animation playback")
ModelAnimationChannel: Node, Path (AnimationPath Translation/Rotation/Scale/
  Weights), Interpolation (AnimationInterpolation Step/Linear/CubicSpline),
  Times (s), Values (packed floats: ComponentCount per key, x3 for cubic
  spline = in-tangent, value, out-tangent), ComponentCount, KeyCount, EndTime,
  Sample(float time, Span<float> destination)  glTF evaluation, no allocation
ModelInstance   per-placement state; no GPU objects
  Model, World (Matrix4x4), Visible
  The look, defaults change nothing:
    Tint (Vector3, One)       multiplies the base colour of every part
                              (linear RGB; not the emissive)
    Alpha (float, 1)          multiplies the opacity; below 1 EVERY part is
                              drawn among the blended parts (depth read, not
                              written), so an opaque model can fade (it then
                              shows its own inner faces where it overlaps
                              itself); 0 or less skips the instance; a MASK
                              material tests its cutoff first
    EmissiveStrength (1)      multiplies the emissive of every part
    NeverCull (false)         drawn even when outside the view with
                              ModelRenderer.FrustumCulling on
    CastsShadows (true)       casts into the shadow maps (when the lighting
                              has shadows): opaque and alpha-tested parts,
                              in the current pose; never blended parts,
                              hidden nodes or the instance while Alpha < 1
    ReceivesShadows (true)    shadows fall on every lit part of it
  Nodes: SetNodeVisible(node, bool), SetNodeVisibleNamed(name, bool) -> bool
        (false: no such node), IsNodeVisible(node), ShowAllNodes(),
        HasHiddenNodes. A hidden node's parts are not drawn, nor those of its
        descendants (its pose is still computed); for a skinned mesh hide the
        node that carries the mesh, not a joint. Per instance; the instance's
        other parts stay batched with the other instances.
  GetNodeWorldMatrixNamed(name) -> Matrix4x4? (null: no such node) - the
        node's CURRENT world matrix, to put a light or an effect on a moving
        part: read it after the frame's animation update.
  LocalTransforms -> ReadOnlySpan<NodeTransform> (read-only),
        GetLocalTransform(i), SetLocalTransform(i, in t)
  BeginPoseEdit() -> ModelPoseEdit (ref struct; dispose it - `using`):
        LocalTransforms (Span<NodeTransform>, writable), GetMorphWeights(node)
        (Span<float>, writable), Dispose() ends the edit and marks the pose
        changed. While an edit is open, NodeMatrices, GetNodeWorldMatrix,
        GetJointPalette, UpdateNodeMatrices, ModelRenderer.Draw and
        Animation.Update/Evaluate throw InvalidOperationException, so a write
        can never be missed. EndPoseEdit(), IsEditingPose.
  NodeMatrices -> ReadOnlySpan<Matrix4x4> node-to-model, recomputed when the
        pose changed; GetNodeWorldMatrix(i) = NodeMatrices[i] * World
  GetMorphWeights(node) -> ReadOnlySpan<float> (absolute weights; start at
        the node's default weights), SetMorphWeight(node, target, w),
        SetMorphWeights(node, ReadOnlySpan<float>), ResetPose(),
        UpdateNodeMatrices(),
  GetJointPalette(skin) -> ReadOnlySpan<Matrix4x4>: per joint
        InverseBindMatrices[j] * NodeMatrices[Joints[j]] (model space; times
        World for world space); cached until the pose changes, no allocation
  PoseVersion (increments on every pose change)
  Animation -> AnimationPlayer (created on first use), HasAnimationPlayer
ModelRenderer : GraphicsResource
  Begin(RenderPass, Camera, SceneLighting = null), Draw(ModelInstance), End()
  FrustumCulling (false), ViewVolume (CullVolume during a pair, else null),
  LastCulledInstanceCount, LastLocalLightCount: see FRUSTUM CULLING and
  LOCAL LIGHTS; LastShadowDrawCallCount, LastShadowedSpotlightCount,
  SunShadowMap: see SHADOWS; DrawLod(LodInstance), SelectLod(LodInstance),
  LodDistanceScale (1): see LEVEL OF DETAIL
  Instances of one model are batched: ONE instanced draw per primitive for
  all of them (per run of instances drawn alike: mirrored instances, those
  with a hidden node and those with Alpha below 1 leave the shared draw only
  for the parts concerned); opaque/mask first, blended after (depth
  read-only). Poses and looks are read at the pair's first finishing call. No
  per-frame allocation once warm (a pair with shadows makes a few small
  objects for its shadow passes). LastDrawCallCount, LastInstanceCount (both
  halves of the last pair), Forget(Model) (drop the renderer's materials,
  texture transforms and overrides for a model).
  THE FINISHING STEP IN TWO HALVES:
    EndOpaque()            the OPAQUE and alpha-tested parts of everything
                           queued; the pair stays open (Draw after it, or a
                           second EndOpaque, throws InvalidOperationException)
    EndBlended()           the BLENDED parts (alpha mode BLEND, and every part
                           of an instance whose Alpha is below 1), back to
                           front; ends the pair. Without EndOpaque first it
                           draws only the blended parts.
    EndBlended(laterPass)  the same into a LATER pass of the same frame on
                           the same target (loading colour and depth)
    End()                  both halves, in that order (what End always did)
  THE DRAWING ORDER of a scene with a sky: opaque, then the skybox, then
  blended - with End() before the skybox, a blended part with only sky
  behind it is covered by the sky (it writes no depth):
      models.Begin(pass, camera, lighting);
      foreach (ModelInstance instance in instances) models.Draw(instance);
      models.EndOpaque();
      sky.Draw(pass, camera, lighting);
      models.EndBlended();
  TWO OPTIONS - set both to true to draw as the WebPlatform renderer does;
  the defaults (false) keep this renderer's established picture:
    SortBlendedByCurrentPose   blended parts sorted by where each is NOW (its
                           centre moved by the instance's current morph
                           weights and, for a skinned part, by the average of
                           its skin's current joint matrices) instead of the
                           rest-pose centre moved by its node. A key per part
                           and instance, not a per-triangle sort.
    TwoPassDoubleSided     a part both BLENDED and DOUBLE-SIDED is drawn twice
                           at its place in the back-to-front order - back
                           faces, then front faces - so its far side blends
                           under its near side (exact for convex shapes: a
                           glass ball, a bottle). Off: one draw of both faces
                           in triangle order.
  ANIMATED MATERIAL TEXTURES (this renderer's copy of the material; every
  instance of that model drawn by this renderer shows it, the Model is not
  changed; set once per frame, before the frame's first Begin):
    SetMaterialTextureTransform(model, material, ModelTextureKind, Matrix3x2)
        replaces the slot's texture-coordinate transform (KHR_texture_
        transform): scroll a river with slot.Transform *
        Matrix3x2.CreateTranslation(time * speed, 0); pass slot.Transform to
        restore it.
    SetMaterialTextureOverride(model, material, ModelTextureKind, GpuTexture)
        the slot samples another texture (null: its own again) - a flipbook:
        animated.GetFrameTexture(elapsed) each frame. A bind group is kept
        per texture combination (the last thirty-two), so going round a
        flipbook's frames makes no new ones. The texture: single-sampled 2D,
        one layer (or a CreateLayerView view), TextureBinding, a filterable
        colour format (sRGB for base colour and emissive).
    Both: material index (-1 = DefaultMaterial); only a slot that HAS a
    texture (whether a slot has one decides the shader) - otherwise
    InvalidOperationException; a bad index ArgumentOutOfRangeException; a
    non-finite transform or an unusable texture ArgumentException.
  STATISTICS: FrameStats -> ModelRenderStats { DrawCalls, OpaqueDrawCalls,
    BlendedDrawCalls, Instances, OpaqueInstances, BlendedInstances,
    CulledInstances, ShadowPasses, ShadowDrawCalls, CulledLods, FadingLods,
    LocalLights, ShadowedSpotlights } over every pair of the current frame
    (read after the frame's last pair; the next frame's first Begin starts
    from zero). DrawCalls and Instances are the sums of the two halves; a
    two-pass part counts two draw calls and one instance. CulledInstances
    counts with FrustumCulling on; LocalLights is the most local lights any
    pair of the frame shaded (a later pair with fewer does not lower it).
    ShadowPasses (one per sun cascade and casting spotlight of every pair)
    and ShadowDrawCalls count the shadow passes (not part of DrawCalls);
    ShadowedSpotlights is the most casting spotlights any pair had.
    CulledLods and FadingLods count the level-of-detail objects DrawLod
    left out whole by culling and drew inside a fade band.
  Shading: glTF 2.0 metallic-roughness (Lambert diffuse, GGX distribution,
  height-correlated Smith visibility, Schlick Fresnel), per material:
    base colour factor x texture (sRGB) x COLOR_0; metallic-roughness texture
    (B = metal, G = rough) x factors; normal map x scale (tangent frame from
    TANGENT or generated tangents; screen-space derivatives when a primitive
    has neither); occlusion x strength (applied to the ambient term);
    emissive factor x strength x texture; KHR_texture_transform and the
    texture-coordinate set per texture slot; KHR_materials_unlit (output =
    base colour x vertex colour); alpha OPAQUE (alpha written 1), MASK
    (discard below the cutoff) and BLEND (drawn after opaque draws, depth
    writes off, sorted back to front per instance and primitive by the view
    depth of the primitive's bounds centre - rest pose, or the current pose
    with SortBlendedByCurrentPose); doubleSided (no culling, back faces shade
    with the flipped normal; a blended one in two passes with
    TwoPassDoubleSided). Per instance: base colour x Tint, opacity x Alpha,
    emissive x EmissiveStrength (x COLOR_0 with EmissiveVertexColor).
    KHR_materials_ior and KHR_materials_specular set the dielectric
    reflectance (factors only); KHR_materials_clearcoat adds an approximate
    coat lobe on the geometric normal; KHR_materials_transmission is not
    rendered (opaque dielectric). Other approximated extensions are ignored.
  Lighting: SceneLighting - up to 8 directional lights, up to 16 local
    lights (point lights and spotlights, LOCAL LIGHTS), Exposure, and an
    ambient term: image-based by default (diffuse = irradiance(N); specular
    = prefiltered(R, roughness) x (F0 x LUT.r + LUT.g), with multiple-
    scattering energy compensation - a white furnace stays white for any
    roughness or metalness; clear coat reflects the environment too) or the
    hemispheric gradient (Ambient = Hemisphere: diffuse from the normal's
    direction, specular from the reflection direction with an analytic
    environment-BRDF fit). Occlusion maps scale the ambient term. Shadows of
    the key light and of spotlights darken their direct light only (SHADOWS
    below); the ambient term is never shadowed.
  Skinning (GPU): every skinned primitive of a node with a skin is skinned in
    the vertex shader from JOINTS_0/WEIGHTS_0 (Model.SkinBuffer) and the
    instance's joint palette (GetJointPalette); normals and tangents are
    skinned too; the skinned mesh node's own transform is ignored (glTF rule).
  Morph targets (GPU): position, normal and tangent deltas from a per-model
    storage buffer, weighted by the instance's GetMorphWeights(node) minus
    the mesh default weights already baked into the vertex buffer.
  Colour output: shading is linear. sRGB targets (RGBA8UnormSrgb,
    BGRA8UnormSrgb) encode in hardware; 8/10-bit UNORM targets (RGBA8Unorm,
    BGRA8Unorm, RGB10A2Unorm) get the same encoding from the shader, so both
    show the same picture; float targets (RGBA16Float ...) receive linear
    values. Blending on a UNORM target mixes encoded values.
  GPU data per Begin/End pair: one 112-byte record per instance (world
    matrix, matrix and weight bases, emissive strength, tint and alpha,
    flags) plus its node matrices, joint palettes and morph weights, written
    to grow-only storage buffers read in the vertex shader (needs storage
    buffers in the vertex stage: Vulkan, Metal and Direct3D 12 devices have
    them). Pipelines are cached per (shader features plus the pipeline-only
    mirrored / faded / back-faces / front-faces flags, colour format, depth
    format, sample count); a model's materials, draw uniforms and morph
    deltas are created on its first draw (Forget drops them).
  Mirroring: a node-to-world matrix with a negative determinant (a mirroring
    node or instance transform; for skinned primitives the instance's World)
    draws with clockwise front faces, as glTF requires: a cached pipeline
    variant (no extra shader); instances whose World mirrors are batched after
    the others, so a batch costs at most one extra draw per primitive (more
    only when node-level mirroring alternates between instances). Normal-map
    bitangents follow the mirroring (vertex tangents and the derivative frame).

Animation playback (node animation; skinning and morph weights follow)
---------------------------------------------------------------------
Clips (Model.Animations) are shared, immutable model data; each instance has
its own AnimationPlayer (instance.Animation, created on first use).
AnimationPlayer
  Play(int clip | string name, AnimationLoopMode loopMode = Loop,
       float speed = 1, float startTime = 0, int layer = 0) -> AnimationState
       replaces every clip on that layer, weight 1
  CrossFade(clip | name, float duration, loopMode, speed, startTime, layer)
       -> the new state (weight 0 -> 1 over duration); the layer's other
       clips fade to 0 over the same time and stop
  Blend(clip | name, float weight, loopMode, speed, startTime, layer)
       -> adds a clip beside the others (weighted / layered blending)
  Update(float deltaSeconds)  advance playheads and fades, write the pose,
       raise ClipFinished. Allocation-free.
  Evaluate()  write the pose at the current playheads (after seeking, or
       right after Play - Play itself does not touch the pose)
  static UpdateAll(ReadOnlySpan<ModelInstance>, float deltaSeconds)  (skips
       instances that never used Animation; List: CollectionsMarshal.AsSpan)
  Stop() / Stop(int layer) / Stop(AnimationState)  the stopped clip's
       properties return to the rest pose
  Speed (scales all clips and fades), Paused, IsPlaying, StateCount,
  GetState(i), FindState(clipIndex), ClipFinished (Action<AnimationState>;
  called for each once-clip that reached its end in that Update; it may start
  other clips), Instance, Model, const MaxStates = 8 (the default limit)
  GetMaxStates() / SetMaxStates(limit)  the most clips THIS player plays at
       once, cross-fades included (at least 1). Starting a clip beyond it
       stops the faintest clip that is fading out, else throws
       InvalidOperationException. A lower limit stops nothing that plays; it
       applies to the next start. Raising it allocates once; updating still
       allocates nothing.
AnimationState  (pooled by the player and reused after it stops: keep a
  reference only while IsActive)
  Clip, ClipIndex, Name, Duration, IsActive, LoopMode, Speed (negative =
  backwards), Paused, Layer, Weight (setting it cancels a fade), IsFading,
  FadeTo(weight, duration, stopWhenZero = false), Time (playhead 0..Duration;
  set = seek: wraps for Loop/PingPong, clamps for Once), NormalizedTime,
  LoopCount, IsFinished (Once reached its end; holds the last frame),
  FinishedThisUpdate, LoopedThisUpdate, Stop()
AnimationLoopMode (shared with AnimatedTexture): Loop, PingPong (forward,
  then backward), Once (hold the last frame)
Interpolation (glTF 2.0 Appendix C): STEP holds each key until the next key
  time; LINEAR lerps, rotations slerp on the shorter arc; CUBICSPLINE is the
  Hermite spline with in/out tangents scaled by the key interval (rotations
  normalised). Before the first key = the first value; after the last key =
  the last value. Each playing state keeps a key cursor per channel (O(1)
  for forward playback, binary search after a jump).
Blending: per animated property (node translation, rotation, scale, morph
  weights) the states of one layer average by weight (rotations: weighted
  quaternion sum, hemisphere-corrected, normalised; weights above 1 in total
  are normalised). Layers apply in ascending order; each replaces what lies
  below (the rest pose, then lower layers) by its summed weight up to 1. So
  one clip fading in from 0 blends from the rest pose, a cross-fade keeps the
  weights summing to 1, and a higher layer overrides only the properties its
  clips animate. Properties no playing clip animates keep their values.
Cost (Release, this repo's timing test, CPU only): one archer clip update
  ~0.15-0.3 us per instance at 50-500 instances (sampling 7 channels and
  writing the pose); always cross-fading ~1 us per instance; node matrices +
  joint palettes are computed lazily by the renderer.

Local lights (point lights and spotlights; model renderer)
----------------------------------------------------------
SceneLighting.LocalLights (List<LocalLight>, empty by default):
  new PointLight(position, Color4 color, intensity, range)
  new SpotLight(position, direction, color, intensity, range, innerAngle,
                outerAngle)   angles in radians from the cone's axis
  lighting.LocalLights.Add(new PointLight(new Vector3(0, 2, 0), Color4.Red, 3f, 6f));
LocalLight (abstract; PointLight and SpotLight are its only kinds):
  Position, Color, Intensity, Range (settable; read at every Begin, so
  lights can move every frame), Radiance (colour x intensity), IsLit,
  static Falloff(distance, range), LightAt(point), Importance(camera
  position)
SpotLight: Direction (need not be unit length), InnerAngle, OuterAngle,
  CastsShadows (false; true: the spot casts shadows - see SHADOWS),
  Cone(angle)
  The light reaching a surface is Color x Intensity x Falloff(distance,
  range) (x Cone for a spot), shaded like a directional light of that
  colour: at 1 m a local light of intensity i lights like a directional
  light of intensity i. Falloff is the inverse square of the distance
  (capped at 1 cm), eased to EXACTLY 0 at Range by the window (1 -
  (d / range)^4)^2 (glTF KHR_lights_punctual's curve; Range =
  float.PositiveInfinity for a plain inverse square). A spot is full
  within InnerAngle, nothing from OuterAngle (at most a quarter turn; an
  inner angle above the outer one is a hard edge), a smooth step between.
  A light with intensity 0 or less, a black colour, a range of 0 or less
  or (a spot) a zero direction lights nothing.
  THE CEILING: SceneLighting.MaxLocalLights (16, fixed) are shaded per
  Begin/End pair. With more, every Begin keeps, among the lights whose
  reach (the sphere of Range) gets into the camera's view, those of
  highest Importance (the brightest channel of Radiance over the squared
  distance to the camera, at least 1 m; equal importance keeps the list
  order) and skips the rest for that pair. renderer.LastLocalLightCount
  says how many it shaded; FrameStats.LocalLights the most of any pair.
  A pair without local lights (none given, none lit, none reaching the
  view) uses the shader variants without the local-light loop: the
  picture and the cost are exactly those of a lighting without them.
  Unlit parts, the MeshRenderer and the SkyboxRenderer ignore local
  lights. No shadows from point lights, no light cookies or profiles, a
  point's highlight (no area lights).

Shadows (model renderer)
------------------------
  OFF by default: a lighting that asks for none draws exactly as before
  (shader variants without shadow code, no shadow map made, no extra pass).
  THE SUN'S SHADOW (the KEY light: LightDirection / LightColor /
  LightIntensity; the AdditionalLights never cast):
    lighting.SunShadows = SunShadowSettings.Covering(min, max);   on
    SunShadowSettings { Enabled (false), MapSize (ShadowMapSize.Size2048),
      RegionMin (-10, -10, -10), RegionMax (10, 10, 10), Softness (9),
      Strength (1), Cascades (1), CascadeReach (+infinity),
      CascadeSplitWeight (0.7), CascadeBlend (0.1) }   (the defaults)
  ONE REGION and, by default, ONE map: outside the box nothing is in the
  sun's shadow, and a texel is the box's width over the map size, so keep
  the box as small as the scene allows (the box given to
  OrbitController.FrameBox is a good one). Casters between the box and the
  sun still cast into it. ShadowMapSize: Size1024 / Size2048 / Size4096
  (4 bytes a texel). Softness = the samples averaged per pixel: 1 (a hard
  edge), 4, 9, 16 or 25 (a square grid one texel apart; other values round
  to the nearest square). Strength 0..1: how much of the key light's light
  the shadow takes (ambient and image-based light are never shadowed).
  CASCADES (Cascades 1, the default: the one map above, exactly):
    SunShadowSettings.Covering(min, max).WithCascades(4, 400f)
  With 2 to SunShadowSettings.MaxCascades (4) the camera's view is cut in
  depth out to CascadeReach (+infinity: as far as the region) and each
  slice gets a map of its own (MapSize each), fitted round it inside the
  region: sharp near the camera, coarser far off, no sun shadow beyond the
  reach. CascadeSplitWeight 0 cuts in equal steps, 1 in equal ratios;
  CascadeBlend (0..0.5) is the share of each slice over which it blends
  into the next (0 a hard switch; the last fades out towards the reach).
  The maps move in whole texels and keep their size as the camera turns, so
  edges do not crawl. Each cascade is one more shadow pass and one more map
  of memory. WithCascades sets the two values on the settings it is called
  on and returns them.
  SPOTLIGHT SHADOWS: spot.CastsShadows = true, and lighting.SpotShadows:
    SpotShadowSettings { MapSize (Size1024), Softness (9), Strength (1) }
  At most SceneLighting.MaxShadowedSpotlights (4) cast in a pair: the first
  casting spotlights among the chosen local lights, most important first;
  the others still light, without shadows. A spot's shadow covers its cone
  (up to 85 degrees from its axis) out to its Range (the camera's FarPlane
  for an infinite range).
  PER INSTANCE: CastsShadows and ReceivesShadows (both true). What casts:
  the opaque and alpha-tested parts (through their cut-out) of an instance
  that casts, in its CURRENT pose (skins and morphs included); never
  blended parts, hidden nodes, or an instance whose Alpha is below 1. What
  receives: every lit part of an instance that receives, blended and faded
  ones too. With FrustumCulling on, each shadow pass culls against its own
  light's volume, so a caster outside the camera's view (behind it, beside
  it) still casts; with it off every caster is drawn in every pass.
  THE CALLS DO NOT CHANGE: switch shadows on in the SceneLighting and draw
  as always (Begin, Draw, EndOpaque, skybox, EndBlended - or End). The
  pair's FIRST FINISHING CALL draws the shadow passes on a frame of the
  renderer's own and submits it at once, before the frame you record into
  is submitted, so the maps are finished before anything samples them -
  with a frame from BeginFrame(), BeginFrame(CommandEncoder) or a shared
  texture target's BeginFrame(target, depth) alike. Several pairs in one
  frame each keep their own maps. Submit each frame before the next
  frame's first Begin. Shadow maps are Depth32Float 2D arrays, always
  single-sampled (also on a 4-sample target). The bias against shadow acne
  (a fixed depth bias, a normal offset of 1.5 texels and a slope-scaled
  bias in the shadow passes) is not a setting.
  renderer.SunShadowMap -> SunShadowMap (null without the sun's shadow):
    from the pair's first finishing call until the next Begin, the sun's map
    and its numbers for a receiver of your own: View (2D Depth32Float view;
    with cascades the LAST cascade's layer, which covers the whole view out
    to the reach), ArrayView (2D-array view, a layer per cascade), Sampler
    (the LessEqual comparison sampler), Matrix (world to the map's clip
    space), Texel (1 / size), DepthBias, NormalOffset, Softness (samples per
    side), Strength, Layer, Cascades (a SunShadowCascades; null for the
    single map; else Count, ViewAxis, Blend, Splits, Matrices, DepthBiases, NormalOffsets). Sample
    it as the model shader does: the point moved NormalOffset along its
    normal, through Matrix, x and y to 0..1 (y down), Softness x Softness
    comparisons one Texel apart against its depth minus DepthBias,
    averaged, mixed from 1 by Strength. The views are the renderer's: never
    dispose them, use them in the same frame.
  Statistics: renderer.LastShadowDrawCallCount, LastShadowedSpotlightCount
  (the last pair); FrameStats.ShadowPasses, ShadowDrawCalls,
  ShadowedSpotlights (the frame).

Frustum culling (model renderer)
--------------------------------
  models.FrustumCulling = true   OFF by default (every visible instance is
        drawn, as this renderer always did); turn it on to match the
        WebPlatform renderer, where it is on. On, an instance whose model's
        CULLING BOUNDS, placed by its World, lie entirely outside the
        camera's view (behind it, beyond FarPlane, off to a side) is left
        out at the pair's first finishing call: its pose is not copied and
        nothing of it is uploaded or drawn. It was not visible, so the
        picture is the same; only the counts change:
        LastCulledInstanceCount (the last pair) and
        FrameStats.CulledInstances (the frame). A model all of whose
        instances are culled makes no GPU state.
  instance.NeverCull = true      drawn even when outside
  models.ViewVolume -> CullVolume, the view the current pair culls against
        (null outside a pair; the renderer's own object, updated at every
        Begin - use CullVolume.FromCamera to keep one)
  THE BOUNDS: model.CullingBoundsMin / CullingBoundsMax - the rest bounds
  grown to hold every pose the model's clips reach: every clip sampled
  over the rest pose (often enough that no rotation turns more than 10
  degrees between samples), skinned parts per joint, morph targets at any
  weight from 0 to 1, plus a margin of 2% of the diagonal for a model with
  clips (a model without clips keeps its exact box). Worked out once: the
  vertex part at load, the clips when either corner is first read (or the
  renderer first culls the model). NOT covered: a pose set by
  hand beyond the clips, a vertex your own shader moves, two blended clips
  that each move a different node of one chain far at once - give such an
  instance NeverCull.
CullVolume (the same test for your own use; immutable):
  CullVolume.FromCamera(camera, aspect), FromViewProjection(matrix) (a
  light's orthographic matrix gives a box), FromPlanes(params planes)
  (Vector4: normal xyz, d w; inside where dot(normal, p) + d >= 0; normalised,
  invalid planes left out); Planes, ContainsPoint(p), IntersectsBox(min,
  max), IntersectsTransformedBox(min, max, world) - false only when the
  box is CERTAINLY outside (wholly beyond one plane; a box near a corner
  counts as inside); an empty box (min above max) is outside, a
  non-finite transform never culled.

Level of detail (model renderer)
--------------------------------
  One object, several models, chosen by the camera's distance - and NOTHING
  POPS: inside a fade band both levels are drawn, each through a
  complementary pixel pattern, so one dissolves into the other.
      LodInstance tree = new LodInstance(Matrix4x4.CreateTranslation(position), new[]
      {
          new LodLevel(detailed.CreateInstance(), 60f),
          new LodLevel(threeBushes, 250f),            // a SET of instances
          new LodLevel(card.CreateInstance(), 800f),  // a cut-off
      });                                              // most detailed first
      tree.FadeBand = 0.15f;
      // every frame, between Begin and EndOpaque:
      if (models.SelectLod(tree).Kind != LodStateKind.Culled)
      {
          foreach (LodLevel level in tree.GetShownLevels())
              AnimationPlayer.UpdateAll(level.Instances, dt);
      }
      models.DrawLod(tree);
  LodLevel(IEnumerable<ModelInstance> instances, float maxDistance) /
  LodLevel(ModelInstance instance, float maxDistance): a level is used out
  to its MaxDistance; float.PositiveInfinity (last level only) means no
  cut-off; an empty level is a gap. Instances (a List you may change).
  A level instance's own World is its place WITHIN the object: it is drawn
  at instance.World * lod.World, and distances are measured to
  lod.World's translation. new LodInstance(world, levels) throws
  ArgumentException for no level, a distance not above 0 (or NaN),
  distances that do not grow, and an infinite distance before the last.
  LodInstance: World, FadeBand (DefaultFadeBand = 0.1: the last part of
  each level's range, as a fraction, never reaching back past the level
  before; 0 is a hard switch), Hysteresis (DefaultHysteresis = 0.02: the
  distance the choice uses follows the camera's with that slack, so a
  camera hovering at a boundary causes no flicker), NeverCull, Levels,
  SetMaxDistance(i, d) (same checks), GetShownLevels() (the levels shown at
  the last choice: animate only these), State -> LodState, Position,
  Select(cameraPosition, scale = 1) (the choice without a renderer),
  Bounds ((Min, Max)? of every level's instances, worked out on each read).
  LodState (readonly record struct; default = NotDrawn): Kind
  (LodStateKind NotDrawn, Culled, Level, Fading, BeyondCutOff), Level (the
  level shown, or fading out), NextLevel (fading in; -1 at the final
  cut-off), Progress (0..1 in steps of 1/64), IsFading, Coverage(level),
  IsShown(level), GetShownLevels() -> (Level, Coverage)[]; LodState.Whole(i),
  LodState.Fade(from, to, progress) to compare against.
  models.DrawLod(lod) and models.SelectLod(lod) (the choice without drawing;
  DrawLod then chooses the same) go between Begin and EndOpaque (otherwise
  InvalidOperationException). models.LodDistanceScale multiplies every
  level distance, band and cut-off (a quality setting: above 1 shows detail
  further out; a value that is not a positive number is taken as 1).
  FrameStats.CulledLods and FadingLods count the objects.
  THE RULES: with FrustumCulling on, an object is culled whole first (state
  Culled, nothing measured) when its bounds are outside the camera's view and
  outside every shadow pass's volume; then each level instance goes through
  Draw's own rules (Visible, Alpha, its own culling, the shadow switches).
  The fade is an 8 x 8 ordered dither per PIXEL, so it looks the same at 1
  and 4 samples and needs no sorting; BLENDED parts fade by alpha instead (no
  holes; a pair in mid-fade is a little less opaque than one part). A fading
  level casts through the same pattern, so its shadow thins out with it.
  The first fade of an object compiles its dithered shader variants: a short
  stutter is possible then. ONE LodInstance follows ONE camera (two views of
  one object: two LodInstances). The application supplies the simpler
  models.

Picking, labels and framing
---------------------------
  camera.WorldToScreenPoint(world, width, height) -> ScreenPoint { X, Y,
        Depth, ViewDistance, InFront, InView }: X and Y in pixels from the
        target's top-left corner, y down (meaningful only when InFront);
        Depth the depth-buffer value (0 near, 1 far); ViewDistance the
        distance in front of the camera along its view (negative behind;
        sort or scale labels by it); InView = in front, between the near
        and far planes and inside the target. There is NO occlusion test:
        a label of a thing behind a wall still shows. WorldToScreen (a
        Vector3) is unchanged.
  camera.ScreenToRay(x, y, width, height) -> Ray through a pixel (the
        pointer position in the target's pixels): from the camera's
        position (perspective), or parallel rays from the plane through it
        (orthographic); a unit direction, so hit distances are world units.
  Ray (readonly struct): new Ray(origin, direction) (normalises; a zero
        direction stays zero and hits nothing), Origin, Direction,
        At(distance), IntersectBox(min, max) -> float? (where it enters the
        box, or leaves it when it starts inside; null on a miss, behind the
        origin, or for an empty or non-finite box),
        IntersectTransformedBox(min, max, world) -> float? (the box under
        any affine transform, tested exactly in its own space),
        NearestBoxHit(boxes) -> (int Index, float Distance)? over a span or
        any sequence of (min, max, Matrix4x4) - the nearest, the first of a
        tie
      Ray ray = camera.ScreenToRay(mouseX, mouseY, width, height);
      (int Index, float Distance)? hit = ray.NearestBoxHit(instances.Select(
          i => (i.Model.BoundsMin, i.Model.BoundsMax, i.World)));
  It tests BOXES, not triangles: the rest-pose bounds miss an animated pose
  that reaches outside them, and CullingBoundsMin/Max (every clip's reach)
  can be much larger than the model - pick with the one that suits it.
  camera.FitDistance(radius, aspect): the distance at which a sphere of
        that radius is wholly in view from ANY direction (perspective:
        radius / sin of the narrower half angle, at least radius +
        NearPlane; orthographic: radius + NearPlane)
  camera.FitOrthographicHeight(radius, aspect): 2 x radius / min(aspect, 1)

The orbit controller (plain values from any toolkit)
----------------------------------------------------
OrbitController drives an OrbitCamera from values your toolkit's events
give - the library has no input of its own. Pixels are the target's pixels,
y down.
  new OrbitController() / (OrbitCamera orbit) / (orbit, OrbitLimits limits)
        the orbit's pitch and distance are brought within the limits at once
  Motions (each returns true when the camera changed):
    DragBy(Vector2 delta, OrbitDragMode mode = Orbit)  one pointer's move:
        Orbit - THE CONTENT FOLLOWS THE POINTER: a drag right swings the
        scene right (yaw falls by YawPerPixel = 0.008 per pixel), a drag
        down tips its near side down (pitch grows by PitchPerPixel =
        0.006); Pan - see Pan (orbits while PanEnabled is false). Decide the
        mode at every move (right / middle button or Shift held = Pan):
        switching mid-drag goes on without a jump.
    Pan(Vector2 delta)   the target moves in the screen plane so the content
        at its depth follows the pointer EXACTLY at any zoom (needs
        SetViewport); nothing while PanEnabled is false
    Wheel(float amount)  a positive amount (towards the user) zooms out by
        WheelZoomOut (1.1), a negative one in by WheelZoomIn (0.9); the
        size of the amount does not matter. Zoom about the target.
    Zoom(float factor)   multiplies the distance
    Pinch(previousSpread, spread, midpointDelta)  two fingers: the distance
        follows the spread (apart zooms in), the target the midpoint
    PointerDown(id, position) / PointerMove(id, position, mode) /
        PointerUp(id), PressedPointerCount - the same from raw pointer
        positions: one pointer drags, two pinch and pan by their midpoint
  Per frame, in this order:
    controller.Update(deltaSeconds);         (or UpdateToTime(seconds))
    controller.SetViewport(camera, viewHeightInPixels);
    controller.Apply(camera);
  Until SetViewport it assumes a default Camera on a view
  OrbitController.AssumedViewportHeight (600) pixels high.
  AUTO-ORBIT: until the first drag or pan the yaw is AutoOrbitStartYaw +
  AutoOrbitSpeed x Time (0.7 + 0.18 t); a wheel or a pinch without panning
  does not stop it. IsAutoOrbiting, SetAutoOrbit(true) resumes it from
  where the camera is.
  OrbitLimits (record struct; new OrbitLimits() = pitch 0.05..1.35,
  distance 3..30): MinPitch, MaxPitch (may be negative: below the target,
  looking up), MinDistance, MaxDistance. PanEnabled (true), PanBounds
  ((Vector3 Min, Vector3 Max)?, null = anywhere): the target is held in it.
  ORTHOGRAPHIC ZOOM: for an orthographic camera Apply also sets
  OrthographicHeight in proportion to the distance, so the wheel and the
  pinch scale the picture within the distance limits; the proportion is
  taken from the camera at the first Apply, set by FrameBox, and taken
  again when you changed OrthographicHeight yourself since the last Apply.
  Keep the Camera between frames.
  FrameBox(min, max, camera, aspect) -> bool   aims at a WORLD-space box:
        target = its centre, PanBounds = the box, distance = FitDistance of
        its bounding sphere (seen whole from every direction) and the
        distance limits that distance x FrameMinDistanceFactor (0.3) and x
        FrameMaxDistanceFactor (3); orthographic: the next Apply sets the
        height to FitOrthographicHeight. Yaw, pitch, pitch limits and the
        auto-orbit are kept; false (nothing changed) for a non-finite
        corner. The camera's planes are not changed: keep FarPlane beyond
        the farthest distance plus the box's radius. For a model under a
        world matrix pass the box of its corners placed by World; for an
        animated model use CullingBoundsMin/Max.
  The plain OrbitCamera is unchanged and still fine on its own.

Environments, sky and tone mapping (image-based lighting)
---------------------------------------------------------
GraphicsContext
  CreateEnvironment(string path, EnvironmentOptions options = null)
        equirectangular (2:1) panorama: Radiance .hdr (linear HDR, detected
        by its #?RADIANCE / #?RGBE signature), JPEG XL (detected by its
        signature; float, linear-light, PQ, HLG and wide-gamut files are
        converted to linear sRGB with the HDR range kept - values above 1
        stay; 8/16-bit sRGB files give LDR light), or any other image
        CodeBrix.Imaging decodes (PNG, JPEG ...: taken as sRGB and linearised
        = LDR light).
        OpenEXR -> NotSupportedException; missing -> FileNotFoundException;
        undecodable -> InvalidDataException. Label = the file name.
  CreateEnvironment(Stream, options), CreateEnvironment(FloatImage, options)
  CreateEnvironment(CodeBrix.Imaging.Image, options)   Image<RgbaVector> /
        Image<HalfVector4> = linear floats; other pixel types = sRGB. GOTCHA:
        Image.Load<RgbaVector>("x.jxl") keeps the file's own transfer curve
        (Imaging writes float JPEG XL on the sRGB curve), so pass .jxl files
        by path or stream instead - those decode to linear light - or decode
        them yourself with new JxlDecoder { TargetColor =
        JxlTargetColor.LinearSrgb }
  CreateProceduralSky(ProceduralSkyOptions sky = null, EnvironmentOptions options = null)
  DefaultEnvironment   procedural sky (ProceduralSkyOptions defaults, cube
        256), built on first use, owned by the context - do not dispose
  BrdfLut   128 x 128 RG16Float split-sum LUT (u = N.V, v = roughness;
        R = scale, G = bias of F0), rendered once per context, owned by it
  CreateSkyboxRenderer(), CreateToneMapper()
EnvironmentMap : GraphicsResource   (immutable; dispose when unused)
  Radiance (RGBA16Float cube view, full mips), Irradiance (cube view:
  irradiance / PI, so a white matte surface with normal n shows
  Irradiance(n)), Prefiltered (cube view; mip m = GGX roughness m /
  (PrefilteredMipLevels - 1)), Size, IrradianceSize, PrefilteredSize,
  PrefilteredMipLevels, IsProcedural. Cube layers +X, -X, +Y, -Y, +Z, -Z.
  Panorama mapping: image centre = -Z, top row = +Y, u grows towards +X.
EnvironmentOptions (all clamped / rounded to powers of two)
  CubeSize (512; 16..4096), IrradianceSize (32; 4..128),
  IrradianceSourceSize (32; the radiance mip integrated texel by texel),
  PrefilteredSize (0 = half the cube, max 256), PrefilteredMipLevels (6;
  smallest mip >= 4 x 4), SpecularSampleCount (128 GGX samples per texel,
  filtered importance sampling), MaxSourceWidth (8192: wider panoramas are
  halved on the CPU first), Label
ProceduralSkyOptions
  SunDirection (the direction sunlight TRAVELS, like LightDirection; the
  default equals SceneLighting's default key light), SunColor, SunIntensity
  (0: the disc adds light in directional-light units - 1 = a white matte
  surface facing it shows 1; leave 0 when a directional light plays the
  sun), SunAngularRadius (0.0175 rad), SunGlow (1), ZenithColor,
  HorizonColor, GroundColor (linear radiance), Turbidity (1 clear .. 10
  hazy; 2.5), Intensity (scales the sky, not SunIntensity), Up (+Y)
FloatImage(width, height[, float[] rgb])  linear RGB floats, row-major from
  the top: Width, Height, Pixels, GetPixel, SetPixel, static FromRgba(span, w, h)
RadianceHdrDecoder (static): DecodeFile(path), Decode(Stream),
  Decode(ReadOnlySpan<byte>) -> FloatImage; IsRadianceHdr(bytes). Flat,
  old-style and new-style RLE; "-Y h +X w" and "+Y h +X w"; EXPOSURE is not
  applied. Errors -> InvalidDataException.
SkyboxRenderer : GraphicsResource
  Draw(RenderPass, Camera, SceneLighting lighting = null)   the lighting's
        environment (or DefaultEnvironment) x EnvironmentIntensity, turned
        by EnvironmentRotation, x Exposure - the look the models are lit with
  Draw(RenderPass, Camera, EnvironmentMap, intensity = 1, rotation = 0, exposure = 1)
  Blur (0 sharp .. 1 = the roughest prefiltered mip), DrawCount
  A full-screen triangle at the far plane (inverse view-projection rays;
  perspective or orthographic); depth test LessEqual, no depth writes:
  draw it AFTER the opaque models in the same pass (cheapest) with depth
  cleared to 1; without a depth view it covers everything, so draw it first.
  Output like ModelRenderer: sRGB targets hardware, UNORM targets shader
  encoding, float targets linear. No allocation per draw once warm.
ToneMapper : GraphicsResource   (the HDR path's last pass)
  Operator (ToneMapOperator.AcesFitted (default; Hill's RRT+ODT fit),
  KhronosPbrNeutral (true base colours up to ~0.8; best for products),
  Reinhard, AcesNarkowicz, Clamp), Exposure (1; multiplies first)
  PreserveAlpha (false): KEEPS THE SCENE'S ALPHA. The source is read as
        PREMULTIPLIED colour (a scene drawn over a transparent clear), the
        curve is applied to the straight colour and the result premultiplied
        again, and it is BLENDED over the target (premultiplied alpha) instead
        of replacing it: where the scene drew nothing the target shows
        through (a checkerboard, a layer below), edges carry no dark or
        bright fringe. Off: the curve on the colour as it is, the source's
        alpha written as it is, the target replaced.
  MapSourceOntoViewport (false): with a viewport set on the pass, maps the
        whole source onto the viewport (an inset). Off: the source covers the
        whole target and the viewport only clips it.
  Apply(GraphicsFrame, GpuTexture hdrSource, RenderTargetView destination)
        its own pass, colour only, cleared to black (to transparent with
        PreserveAlpha); every pixel written; a source of another size is
        scaled (linear filter); a multisampled destination resolves as usual
  Apply(RenderPass, GpuTexture hdrSource)   inside your pass (then draw a
        HUD). Without a viewport the whole source covers the whole target.
        With a viewport set on the pass (pass.SetViewport) the viewport only
        limits where it is drawn - unless MapSourceOntoViewport is true:
        then the WHOLE source is mapped onto that rectangle, so an inset is
        tone mapped in place (the WebPlatform renderer's behaviour).
  static Map(Vector3 linear, ToneMapOperator, exposure = 1) -> Vector3 0..1
        (the same curve on the CPU; encode to sRGB yourself for bytes)
  Source: a filterable float texture (RGBA16Float - e.g. the Color of a
  HeadlessRenderTarget created with TextureFormat.RGBA16Float), single-
  sampled: a multisampled source throws ArgumentException (give it the
  target's resolved Color, not MultisampledColor).
When to use which path:
  LDR (default, simplest): draw models + skybox straight into the window /
    an sRGB or UNORM target; values above 1 clip. Fine for the default sky,
    product shots with moderate light, UI-like scenes.
  HDR: render into an RGBA16Float target (gpu.CreateHeadlessTarget(w, h,
    TextureFormat.RGBA16Float) or your own texture), then ToneMapper.Apply
    into the final target, then draw 2D overlays. Use it with HDRIs (bright
    windows, a sun), strong lights or emissive surfaces.
Build cost (this repo's timing test, Intel UHD iGPU, Vulkan): cube 512 or
  1024 with defaults ~30 ms; procedural sky 256 ~23 ms; BRDF LUT ~45 ms once
  per context (incl. pipeline creation); decoding a 1k .hdr ~5-10 ms.
  Per-frame model cost is the same with or without an environment (the
  frame bind group is cached per environment; rotation is a uniform).

glTF support (loading)
  Supported: .glb and .gltf (external, data-URI and GLB-embedded buffers and
  images); triangle lists, strips and fans; 8/16/32-bit indices and
  non-indexed primitives; POSITION, NORMAL (generated smooth when missing),
  TANGENT (generated for normal-mapped primitives without them: per-triangle
  UV derivatives averaged per vertex, Gram-Schmidt, MikkTSpace-style
  handedness - not bit-identical to MikkTSpace), TEXCOORD_0/1, COLOR_0
  (float or normalised), JOINTS_0/WEIGHTS_0; sparse accessors (vertex
  attributes, indices, morph targets and animation keys - translation,
  rotation quaternions, scale and morph weights); morph targets
  (position/normal/tangent deltas, default weights); skins; node animation
  (translation/rotation/scale/weights; step, linear, cubic spline);
  metallic-roughness materials with every texture slot; KHR_texture_transform
  (incl. texCoord override); KHR_materials_unlit;
  KHR_materials_emissive_strength; KHR_materials_pbrSpecularGlossiness (as
  base colour, approximated); samplers (wrap per axis, nearest/linear,
  mipmap filters); textures shared by materials; PNG/JPEG/WebP/BMP/GIF images.
  Captured but approximated (listed in Warnings / ApproximatedFeatures):
  KHR_materials_clearcoat, _specular, _ior, _transmission, _sheen, _volume,
  _iridescence, _anisotropy, _diffuse_transmission.
  KHR_animation_pointer channels whose pointer names a node's translation,
  rotation, scale or weights (/nodes/{i}/rotation) load as node channels.
  Skipped with a warning: points and lines; KHR_animation_pointer channels
  that target anything else (materials, cameras, lights...) or a node the
  document does not have;
  TEXCOORD_2 and up (slots using them sample TEXCOORD_0); KTX2 / Basis / DDS
  images (the texture is left out).
  Not supported: FBX, OBJ, DAE, STL or any other format; EXR / HDR textures
  inside glTF files (HDR panoramas are environments, see above);
  KHR_draco_mesh_compression and EXT_meshopt_compression (a file requiring
  them fails with InvalidDataException); cameras and punctual lights
  (ignored); scenes other than the default one.

Effects: bloom, glows and particles
-----------------------------------
All three are made from the context (CreateBloomRenderer, CreateGlowLayer,
CreateParticleSystem), are IDisposable, key their pipelines by the target's
formats and sample count (they work at 1 and 4 samples), and are opt-in: a
scene that never uses them draws exactly as before.
BLOOM (the HDR path only): bright things get a soft, wide halo.
  using BloomRenderer bloom = gpu.CreateBloomRenderer();
  bloom.Settings = new BloomSettings { Threshold = 1.2f, Intensity = 1f };
      // defaults: Threshold 1.5, SoftKnee 0.25, Intensity 0.8, Radius 6
      // (levels, at most BloomRenderer.MaxLevels = 8)
  // after the target's last scene pass, outside any pass, before tone mapping:
  bloom.Apply(frame, hdr.Color);
  toneMapper.Apply(frame, hdr.Color, final.View);
  It adds the halo INTO the scene texture itself (its alpha kept), so the
  tone mapper maps it as before. Brightness is the largest channel of the
  linear scene value; the soft knee eases bloom in around the threshold; the
  default threshold is above a white surface under the default key light, so
  ordinary lit surfaces do not glow. Its own passes: a bright pass into a
  half-size copy, a chain of halving copies (one RGBA16Float texture, a mip
  level each, made at the first Apply for a size and kept), blurred down and
  added back up. The scene texture must be a float format with
  RenderAttachment and TextureBinding (ArgumentException says so
  otherwise); RGBA16Float is the one to use - RGBA32Float is taken only on
  a device with BOTH FeatureName.Float32Filterable and Float32Blendable;
  RG11B10Ufloat where the device can draw into it. A MULTISAMPLED texture is
  refused: at 4 samples give it the RESOLVED HeadlessRenderTarget.Color.
  Intensity 0 draws nothing. LastLevelCount. BloomRenderer.BrightPass(color,
  threshold, knee) and ChainSizes(w, h, radius) are its arithmetic on the
  CPU, for tuning. It lights no surface; with ToneMapper.PreserveAlpha the
  halo shows only over what the scene drew.
THE GLOW LAYER: soft, round, camera-facing light sprites in the 3D scene
(lamps, sparks, a sun glint) - a look, not a light.
  using GlowLayer glows = gpu.CreateGlowLayer();   // or new GlowLayer(gpu, capacity)
  // in the scene pass, after EndOpaque and the skybox:
  glows.Begin(pass, camera, timeInSeconds);   // YOUR clock: nothing reads one
  glows.Add(new Glow(position, 0.6f, new Vector3(1f, 0.7f, 0.3f), 3f));
  glows.AddAll(lamps);
  glows.End();                                // in the pass Begin was given
  Glow (readonly record struct): Position, Size (the width in scene units:
  it fades to exactly 0 at half of it), Color (Vector3, LINEAR), Intensity,
  Pulse (GlowPulse?; WithPulse(new GlowPulse(rate, depth, phase)) -
  defaults 1 cycle a second, depth 0.5, phase 0). The pulse is evaluated on
  the GPU from the time given to Begin, so pausing your clock freezes it and
  a seek jumps to the right phase. All camera-facing glows of a pair are ONE
  instanced draw. Depth is tested, never written; the blend is additive
  (colour One + One, the target's alpha kept); into an 8-bit target without
  sRGB the addition is only approximate (prefer an sRGB or float target).
  Texture (GpuTexture, not owned) gives every glow of the layer one shape
  (its colour times its straight alpha, top up); null is the round falloff
  (1 - r^2)^3. Glows added outside Begin/End are not drawn and the next End
  throws InvalidOperationException naming how many. LastGlowCount,
  LastDrawCallCount, IsDrawing. Limits: a hard edge where a glow meets a
  surface (no soft-particle depth read). On the HDR path a glow brighter
  than the bloom threshold blooms.
  ORIENTED GLOWS: glows.AddOriented(glow, facing) with GlowFacing.Camera
  (what Add draws; also default) or GlowFacing.Fixed(right, up): the glow
  lies or stands fixed in the scene, spanning right and up times half its
  size, so unit axes give a glow as wide as a camera-facing one and longer
  axes stretch it (the round falloff becomes an ellipse; the texture's top
  is at the end of up). GlowFacing.Flat(normal, aspect) builds the axes:
  Flat(Vector3.UnitY, 1) lies round on the ground, Flat(Vector3.UnitZ, 3)
  stands upright three times as tall as wide. Seen from both sides; edge-on
  it vanishes. The oriented glows of a pair are one more instanced draw
  after the camera-facing ones (LastDrawCallCount 2).
  THE NEAR FADE: glows.NearFade = new GlowNearFade() (Start 0.5, End 2;
  null, the default, never fades) fades every glow as the camera comes
  close: untouched from End glow sizes away (the camera's distance from the
  centre divided by the size), gone at Start, a smooth step between - so a
  glow the camera is inside does not wash over the view.
GPU PARTICLES: a system simulated by a compute pass (workgroups of 64) and
drawn in one instanced draw with the glow layer's sprites.
  using ParticleSystem sparks = gpu.CreateParticleSystem(new ParticleSystemOptions
      { Capacity = 4096, Seed = 7 });
      // defaults: Capacity 1024 (at most ParticleSystem.MaxCapacity = 1 << 20),
      // Seed 1, Blend GlowBlend.Additive, MaxStep 0.1, Label null
  sparks.Emitter.Shape = EmitterShape.Cone(0.05f, 0.35f);
  sparks.Emitter.Rate = 400f;
  sparks.Settings.Acceleration = new Vector3(0f, -9.81f, 0f);
  sparks.Settings.Drag = 0.4f;
  sparks.Settings.Intensity = 4f;
  // every frame, outside any pass, before the pass that draws:
  sparks.Emitter.Place(nodeWorld);           // position and +Y direction
  sparks.Update(frame, deltaSeconds);
  // in the scene pass, after EndOpaque and the skybox:
  sparks.Draw(pass, camera);
  ParticleEmitter (a class; change it any time before Update): Shape
  (EmitterShape.Point - also default -, Sphere(radius), Box(halfExtents),
  Cone(radius, angle): on a disc facing the direction, moving within the
  angle; its Kind is an EmitterShapeKind), Position, Direction (+Y), Spread (0.3 rad), Rate (50 a second),
  SpeedMin / SpeedMax (1 / 2), LifetimeMin / LifetimeMax (1 / 2 s),
  Place(world), Clone(). ParticleSettings (a class, read at every Update):
  Acceleration, Drag, SizeAtBirth / SizeAtDeath (0.2 / 0.05), ColorAtBirth /
  ColorAtDeath (linear Vector3), OpacityAtBirth / OpacityAtDeath (1 / 1),
  Intensity (1), FadeOut (0.3 of the life). Burst(count), Reset(frame)
  (kills every particle; the same seed gives the same particles again),
  Texture, Capacity, Blend, SpawnedCount, SimulatedTime, AliveAtMost (an
  upper bound worked out on the CPU, no readback: exact when LifetimeMin
  equals LifetimeMax).
  THE CLOCK: a delta of 0 (paused) simulates and spawns nothing (a burst
  waits for the next moving step); a delta above MaxStep is simulated as
  MaxStep (an application that drives a system with a sped-up delta must
  raise MaxStep). The same seed and the same deltas, emitter changes and
  bursts give the same particles on one GPU (an integer PCG hash on the
  GPU). Spawns are spread through a step along the emitter's path from its
  last position, so a moving emitter leaves a trail - and a burst right after
  moving the emitter is smeared along that path too. At capacity the oldest
  particles are replaced. Limits: particles are NOT sorted (transparent ones
  overlap in buffer order); no collisions; ONE Update per frame (a second one
  that moves the clock in the same frame throws InvalidOperationException;
  a delta of 0 never counts); each frame draws the whole capacity, so choose
  it to fit about Rate x the longest life.
  MORE EMITTERS: AddEmitter(emitter) returns its index (at most
  ParticleSystem.MaxEmitters = 256, the first included; the system keeps the
  object); GetEmitter(i), RemoveEmitter(i) (not 0; later indices move down),
  EmitterCount, BurstFrom(i, count); bad indices throw
  ArgumentOutOfRangeException. Emitter is emitter 0. Each emitter has its own
  place, shape, rate, bursts, speeds and lives and leaves its own trail; the
  settings, capacity and drawing are shared (one compute step, one draw).
  When the emitters together spawn more than the capacity in a step, the
  later emitters' share is cut.
  LIT PARTICLES: sparks.DrawLit(pass, camera, lighting) draws them in the
  scene's light: colour times the ambient plus the key light times a
  half-Lambert term ((n.l / 2 + 1/2)^2) on a normal facing the camera, the
  whole scaled by lighting.Exposure as the model renderer's output is. The
  ambient is the hemisphere (AmbientColor, AmbientGroundColor, AmbientUp)
  under AmbientLighting.Hemisphere and the flat AmbientColor under
  Environment (no environment light is read); additional and local lights
  and shadows are not applied.
  STRETCHED PARTICLES: sparks.Stretch = new ParticleStretch() (Factor 0.05,
  Max 4; null, the default, keeps them round) draws each particle longer
  along its motion on the screen: the size plus the distance moved in
  Factor seconds, at most Max sizes, the width unchanged (the texture's
  horizontal along the motion). A still particle, or one coming straight at
  the camera, stays round. It works with DrawLit too.
  GlowBlend: Additive (the default; order-independent, the target's alpha
  kept) or Transparent (premultiplied over the target; not sorted).

Water: wave fields, open-water waves and the water surface
----------------------------------------------------------
Three parts, used together or alone: a simulated WAVE FIELD (rings that
spread, bounce and fade - rain, a pointer, a wake), OPEN-WATER WAVES (a swell
that is an exact function of time), and a WATER SURFACE that draws either or
both in a 3D scene. All opt-in: a scene that never uses them draws exactly as
before.
THE WAVE FIELD (simulated on the GPU, a picture any shader can read):
  using WaveField field = gpu.CreateWaveField(new WaveFieldOptions
      { Columns = 256, Rows = 256, Size = new Vector2(10f, 10f) });
  field.SetRain(new WaveRain());
  field.Drop(WaveDrop.At(new Vector2(3f, 4f)));   // field units, (0, 0) at column 0, row 0
  // every frame, outside any pass, before the passes that read it:
  field.Update(frame, deltaSeconds);             // YOUR clock's delta
  WaveFieldOptions (a class; the field keeps a copy): Columns / Rows 256 (8 to
  2048), Size (10, 10) in field units, WaveSpeed 1 unit a second, Damping 0.6
  (the part of a wave's height left after one second), Edge WaveEdge.Reflect
  (or WaveEdge.Absorb(width = 12) - a sponge band -, or WaveEdge.Wrap; its
  Kind is a WaveEdgeKind),
  StepsPerSecond 120 (1 to 2000), MaxStepsPerFrame 8 (1 to 64), Label. A
  speed the step rate cannot hold is refused (ArgumentException), and the
  message names the highest speed and the lowest StepsPerSecond that would
  hold it (SetWaveSpeed refuses the same way). Drop(WaveDrop { Position,
  Radius 0.08, Depth 0.02 }) (at most WaveField.MaxDropsPerUpdate per update,
  the rest wait), SetWake(slot, new WaveWake { Position, Radius 0.15,
  Strength 0.05, Bob 0, BobRate 1.2 }) (slots 0 to WaveField.MaxWakes - 1; a
  wake presses the path travelled since the last update, so a moving thing
  drags a trough the same at any frame rate; null stops it), SetRain(new
  WaveRain { Rate 1.5, Radius (0.04, 0.08), Depth (0.01, 0.03), Area, Seed 1
  }) (null stops it), SetMask(WaveMask) (per cell 0 water, 1 solid wall,
  between: shallows that damp waves; new WaveMask(columns, rows) /
  WaveMask.FromFunction / FromPicture(CodeBrix.Imaging image, channel,
  columns, rows) / FromRgba / AddDisc; the mask must have the field's grid),
  SetDamping, SetEdge, Reset(frame). The value types WaveDrop, WaveWake,
  WaveRain and WaveStir have their defaults with `new T()`.
  STIRRING TAKES PLAIN VALUES (no input layer): call field.StirPress(pointerId,
  point) on a PRIMARY press, StirMove(pointerId, point) on its moves and
  StirRelease(pointerId) on its release or cancel; `point` is in FIELD UNITS,
  null off the water - in 3D `surface.FieldPoint(camera.ScreenToRay(x, y,
  width, height))`. A press drops WaveStir.Drop and starts wake slot
  MaxWakes - 1, the moves drag it, the release stops it; one pointer stirs
  at a time (StirringPointer), others are ignored. An application that
  stirs with the left button on the water and orbits elsewhere decides at
  the press (FieldPoint of the press's ray) where the press's moves go.
  THE CLOCK: the field steps at a FIXED rate in clock seconds: a delta of 0
  (paused) freezes it, a scaled clock scales it, every display rate gives the
  same water, and the picture is interpolated between steps, so slow motion
  is smooth. IT CANNOT BE REWOUND. ONE Update per frame (a second one throws
  InvalidOperationException). SimulatedTime, StepsTaken, LastStepCount.
  THE PICTURE: field.Surface - an RGBA16Float texture of Columns x Rows, R
  the height, G and B the slopes, A the Laplacian (positive in troughs) -
  filterable, read with a linear sampler and textureSampleLevel; the same
  texture every frame. CpuWaveField is the same simulation on the CPU (slow;
  for tests and read-outs) with HeightDifference(field.Surface.ReadPixels())
  against the GPU picture (expect about a thousandth of the heights - the GPU
  stores halves). Deterministic for the same options, seed, deltas and calls
  on one GPU. LIMITS: a height field - no splashes, spray, breaking waves or
  flow; one clean ring per drop; fixed in place; heights reach the CPU only
  by reading the texture back.
OPEN-WATER WAVES (an exact function of time, in world x / z):
  OpenWaterWaves sea = OpenWaterWaves.FromWind(direction, windSpeed, 8, seed);
      // or new OpenWaterWaves(new[] { new GerstnerWave { Wavelength = 12f,
      //     Amplitude = 0.3f, Steepness = 0.6f }, ... })
  float y = sea.HeightAt(x, z, timeSeconds);      // float things on it
  Vector3 n = sea.NormalAt(x, z, timeSeconds);    // tilt them
  FromWind: waves within 60 degrees of the wind, from its spectrum (stronger
  wind, longer and higher waves; scene units are metres; up to
  OpenWaterWaves.MaxWaves; a wind of 0 or less: no waves). The constructor
  refuses (ArgumentException) waves that would loop over themselves, with the
  factor to scale their steepness by. GerstnerWave (record struct; `new
  GerstnerWave()` has the defaults): Direction 0 (radians about +Y, from +X
  toward +Z), Wavelength 8, Amplitude 0.15, Steepness 0.5, Phase 0, Speed
  null (deep water). WithGravity(g), DisplacementAt, MaxHeight,
  GetRecords(time) / WriteRecords(time, span) (the per-frame
  GerstnerWaveRecord data, phases worked out in double, for a shader of
  your own). Immutable; equal sums compare equal. Pause freezes them; a seek
  shows the right waves at once. LIMITS: repetition with few waves, no
  breaking, foam or spray, deep-water waves only, the waves pass through
  islands and walls.
THE WATER SURFACE (WaterRenderer, WaterSurface) NEEDS A HEADLESS TARGET: it
reads the scene behind it. Draw the scene into a HeadlessRenderTarget with
Depth32Float depth (the HDR target), then, in this order:
  using (RenderPass pass = frame.BeginRenderPass(hdr.View, Color4.Black))  // pass A
  {
      models.Begin(pass, camera, lighting);
      foreach (ModelInstance instance in instances) models.Draw(instance);
      models.EndOpaque();
      sky.Draw(pass, camera, lighting);
  }
  water.CaptureScene(frame, hdr);                                        // outside any pass
  using (RenderPass pass = frame.BeginRenderPass(hdr.View, null, null))    // pass B: LOADS
  {
      water.Draw(pass, new WaterFrame(camera, lighting, timeSeconds,
          models.SunShadowMap), pond);
      models.EndBlended(pass);                     // the same pair, a later pass
      // glows, particles ...
  }
  bloom.Apply(frame, hdr.Color);                   // optional
  toneMapper.Apply(frame, hdr.Color, final.View);
  gpu.CreateWaterRenderer(); CaptureScene copies the resolved colour and the
  depth of the target (ArgumentException for a target without depth or with
  another depth format); Draw needs a capture of THIS frame on the SAME
  target (InvalidOperationException otherwise); several surfaces share one
  capture (they do not see each other). WaterFrame (record struct): Camera,
  Lighting (null = SceneLighting defaults), Time (seconds; the ripples,
  caustics, sheen and open-water waves are exact functions of it), SunShadow
  (models.SunShadowMap after EndOpaque, or null). LastStats ->
  WaterRenderStats { Captures, Surfaces, Vertices, CaptureWidth,
  CaptureHeight, LocalLights }. ReflectionEnvironment (an EnvironmentMap, not
  owned): the off-screen part of the reflection samples that environment
  whatever the ambient mode - a sky in the water under the hemispheric
  ambient (the water's own light stays the hemisphere's; under the
  environment ambient both read this map); null (the default) reflects the
  lighting's environment, or the hemisphere.
  WaterSurface (a class): Center (Y = the water level), Size (10, 10) along
  local X and Z, Rotation 0 (about +Y), Grid 64 quads a side (1 to
  WaterSurface.MaxGrid), Field null (WaterField.Of(field): the field's
  texture and size, HeightScale 1, Displace true - false moves only the
  normals), OpenWaves null, Detail (WaterDetail: fine ripples for the normals
  - Strength 0.06, Wavelength 0.35, Speed 0.4, Seed 1), Look (WaterLook),
  Mask null and Flow zero (below). FieldPoint(ray) (where a picking ray meets
  the still water, in field units - for stirring; null off the water),
  ToField, ToWorld, ToMask, OpacityAt(x, z), HeightAt(x, z, t) and
  NormalAt(x, z, t) (the water level plus the OPEN-WATER waves only; the
  wave field's heights stay on the GPU), GridCell.
  WaterLook (a class, defaults): Absorption (0.45, 0.09, 0.05) per unit,
  ScatteringColor (0.01, 0.05, 0.08), Turbidity 0.12, Refraction 0.25,
  Reflectivity 1, Roughness 0.06, SunGlint 1, Caustics a WaterCaustics
  (Strength 0.7, Scale 1.4, Speed 0.35, Focus 0.5, DepthFade 4; null for
  none), ScreenReflections true, LocalLightHighlights true, ReceivesShadows
  true, SoftShore 0.12, Sheen a WaterSheen (Strength 0 = OFF; above 0 a
  thin-film rainbow sheen on the slopes, with Scale, Drift, SlopeGain and
  HeightGain).
  A SHAPED SURFACE (a round pool, a pond): pond.Mask =
  gpu.CreateWaterMask(WaterCoverage.Ellipse(128, 128, 3f)) (dispose the mask
  when done: it owns that texture). A WaterMask is a coverage picture over
  the rectangle, laid as the wave field is, read from its RED channel with a
  linear filter: at or below Threshold (default 0, kept to 0..0.99) nothing
  is drawn, neither colour nor depth; above it the water fades in, full at
  coverage 1. WaterCoverage is the CPU grid (0 to 255 per cell; at most
  WaterCoverage.MaxCells a side): new (all water), FromFunction(columns,
  rows, (u, v) => ..), Ellipse(columns, rows, feather) (the largest ellipse
  whose fade fits), Polygon(columns, rows, outline, feather) (corners in
  0..1, u along local X, v along local Z, the even-odd rule); Get / Set /
  Sample(uv) / Cells; feather is in cells, so make the cells square on the
  surface. Your own picture: new WaterMask(texture) or
  WaterMask.OfTexture(texture) (no CPU coverage: the CPU answers count the
  whole rectangle as water). With CPU coverage FieldPoint is null where there
  is no water and OpacityAt(x, z) says how much water is drawn there;
  HeightAt and NormalAt consult neither. The wave field and the open-water
  waves still run under the whole rectangle.
  FLOWING WATER (a river): river.Flow = new Vector2(0.8f, 0f) (world units per
  second along x and z) carries the detail ripples, the caustic net and the
  sheen's bands downstream, exact in time and without a jump however long
  the application runs. The wave field and the open-water waves do not flow.
  One velocity for the whole surface (no flow around objects); a flow that
  is not finite counts as zero.
  THE SUN'S CASCADES: with SunShadowSettings.WithCascades the water's glints
  and caustics pick between the cascades as the models do.
  WHAT A WATER PIXEL IS: the scene behind it, shifted by the waves' normal
  (refraction, falling back to the unshifted view where the shifted point
  lies in front of the water) and tinted by the real depth to the bottom
  (absorption and lit scattering); caustics on the bottom, brighter under
  crests, fading with depth and dark in the sun's shadow; a Fresnel
  reflection of the environment mixed with a screen-space reflection of the
  scene; the key light's glint (none in its shadow) and up to
  SceneLighting.MaxLocalLights local lights' highlights, in HDR, so they
  bloom; the optional sheen; and a soft shore where the water is shallow.
  Without the sun's shadow map or local lights the water binds placeholders
  and counts of zero. The water writes depth, so what is drawn after it
  sorts against it. It works at 1 and 4 samples (the capture reads the
  resolved colour and depth sample 0; a multisampled depth texture made by
  the library is bindable for that).
  A WAVE FIELD ON TOP OF OPEN-WATER WAVES (a wake on a lake): a second, small
  WaterSurface over the same capture, its grid lying on the lake's grid lines
  with the same cell, Field = new WaterField(field.Surface, field.Size) {
  Displace = false }, a few millimetres above the lake, drawn after the lake
  in pass B: the two compute the same open-wave heights at the same vertices,
  and the seam does not show.
  The shaders are the WebPlatform graphics crate's water shaders, verbatim.

Presentation
------------
RenderTargetView (struct): ColorView, ColorFormat, Width, Height, DepthView,
  DepthFormat, HasColor, HasDepth, AspectRatio, WithDepth(GpuTexture),
  WithoutDepth()
  SampleCount (1, or 4 for a multisampled target), IsMultisampled,
  ResolveView (the single-sampled view every pass on a multisampled target
  resolves into; null otherwise), Formats (TargetFormats)
  WithResolve(4, TextureView resolveView) - the same views drawn with 4
  samples (the colour/depth views must be of 4-sample textures, e.g. from
  CreateMultisampledTexture), resolving into resolveView; 1 throws
  ArgumentException ("nothing to resolve"), other counts
  ArgumentOutOfRangeException
  new RenderTargetView(TextureView, TextureFormat, width, height) wraps ANY
  view - a texture of yours, another library's; it reports SampleCount 1 and
  its formats are taken on trust (no SetPipeline check).
  RenderTargetView.From(IWebGpuTextureTarget, GpuTexture depth = null) - the
  view of a shared texture target (checks depth size and sample count).
  RenderTargetView.FromMultisampled(IWebGpuTextureTarget, GpuTexture
  multisampledColor, GpuTexture multisampledDepth = null) - see SHARING.
  RenderTargetView.FromDepth(GpuTexture depth) - a DEPTH-ONLY target over a
  depth texture or one layer of a depth array (CreateTextureArray(w, h,
  layers, Depth32Float, RenderAttachment | TextureBinding) then
  CreateLayerView(i)): HasColor false, Formats (Undefined, depth format,
  the texture's sample count); a pass on it has no colour attachment and
  takes pipelines with no colour target (SetPipeline checks). A colour
  texture or one without RenderAttachment throws ArgumentException.
TargetFormats (readonly record struct): Color, Depth, SampleCount,
  IsMultisampled, HasDepth - what a pipeline must agree with; the built-in
  renderers key their pipelines by it.
Multisampling (static): SampleCounts (1, 4), IsSupported(count)
HeadlessRenderTarget : GraphicsResource
  Color, Depth, Width, Height, Format, View, ReadPixels(...), ReadRgba(),
  ReadDepth() (Depth32Float; throws InvalidOperationException at 4 samples)
  SampleCount, SetSampleCount(1 or 4), MultisampledColor (null at 1),
  ReleaseUnusedBuffers() (see MULTISAMPLING)
NativeWindowSource: FromXlib(display, windowId), FromXcb(connection, window),
  FromWayland(display, surface), FromWin32(hinstance, hwnd),
  FromMetalLayer(layer), FromAndroid(nativeWindow); Kind, Display, Window,
  WindowId
WindowSurface : GraphicsResource
  SupportedFormats, SupportedPresentModes, IsConfigured, Format, PresentMode,
  Width, Height, DepthTexture, HasFrame
  Configure(w, h, PresentMode = Fifo, preferredFormat = Undefined,
            withDepth = true, depthTextureFormat = Depth32Float)
        format: the preferred one if supported, else BGRA8Unorm, else
        RGBA8Unorm, else the first supported; present mode falls back to Fifo
  Resize(w, h)   0 x 0 unconfigures (minimised); TryAcquire then skips
  TryAcquire(out RenderTargetView) -> Ready / Skipped (out of date or lost:
        reconfigured for you; timeout; minimised)
  Present()
  SampleCount, SetSampleCount(1 or 4) (default 1; not while a frame is
        acquired), MultisampledColor, ReleaseUnusedBuffers(): see
        MULTISAMPLING

Multisampling (MSAA, anti-aliasing)
-----------------------------------
A target draws with 1 sample per pixel (the default everywhere) or 4 (4x
MSAA) - the two counts every WebGPU implementation supports; any other count
throws ArgumentOutOfRangeException with a message. With 4 samples the passes
draw into a multisampled colour texture (and multisampled depth) and EVERY
pass ends by resolving the colour into an ordinary single-sampled texture
(GraphicsFrame.BeginRenderPass does it from RenderTargetView.ResolveView;
RenderPassOptions.ResolveTarget wins when set). The built-in renderers
(SpriteBatch, MeshRenderer, ModelRenderer, SkyboxRenderer, ToneMapper) key
their pipelines by pass.Target.Formats, so they follow the target by
themselves. Only geometric edges are smoothed (texture shimmer is the
mipmaps' job).
  HEADLESS: gpu.CreateHeadlessTargetWithSamples(w, h, 4[, format, ...]) or
    target.SetSampleCount(4) at any time between frames. target.Color is
    ALWAYS the single-sampled resolved picture: read it, save it, tone map
    it, sample it exactly as with 1 sample. View is the multisampled colour
    and depth with Color as its resolve view; Depth is the multisampled depth
    at 4 samples; MultisampledColor the multisampled colour. The buffers of
    each count are made once and kept (switching back and forth makes
    nothing new); ReleaseUnusedBuffers() frees the other count's. With 4
    samples a pass that LOADS continues from the multisampled buffer, so
    something written into Color another way (a copy, a compute pass) is not
    seen by a later pass on the target and is overwritten by its resolve.
    ReadDepth() throws at 4 samples (WebGPU cannot copy a multisampled
    texture). On the HDR path the resolve averages BEFORE tone mapping, so
    very bright edges stay slightly rough; the final (tone-mapped) target can
    stay at 1 sample.
  WINDOW: surface.SetSampleCount(4). A surface texture cannot be
    multisampled, so the surface keeps a 4-sample colour texture in its
    format (and a 4-sample depth with withDepth) at its size, remade on
    Resize; TryAcquire hands out a multisampled target that resolves into
    the acquired surface texture; DepthTexture is then the multisampled
    depth.
  YOUR OWN VIEWS: colour = gpu.CreateMultisampledTexture(w, h, format), depth
    = gpu.CreateMultisampledTexture(w, h, Depth32Float), then
    new RenderTargetView(color.View, format, w, h).WithDepth(depth)
    .WithResolve(4, singleSampledView).
  YOUR OWN PIPELINES on a target whose count can change: build one per
    pass.Target.Formats (WithSampleCount(pass.Target.SampleCount)); a
    mismatch throws from SetPipeline with the fix (see RenderPass).
  Memory: about four times the target's colour and depth.
  Multisampled depth textures are also texture bindings (read with
  textureLoad from texture_depth_multisampled_2d).

Text: fonts from bytes, shaping, a glyph atlas, paragraphs, text textures
--------------------------------------------------------------------------
Namespace CodeBrix.WebGpu.Graphics.Text (see KEY NAMESPACES for the names it
shares with CodeBrix.Imaging.Fonts). Fonts are read and shaped by
CodeBrix.Imaging's font stack; nothing here draws by itself except the two
GPU helpers of the atlas, SpriteBatch.DrawText and the text textures.

FONTS COME FROM BYTES ONLY - the application's own font files (embedded
resources, files it ships). There is no system font lookup and NO FALLBACK
FONT: a character the font lacks is drawn as that font's own .notdef glyph
(glyph 0; a box in many fonts, nothing in some) and REPORTED
(MissingCharacter), never looked up in another font.

UNITS. Sizes are the em size in PIXELS (the pixels you draw in). Positions
are pixels, x right, y DOWN, from the text's ORIGIN: the start of the first
line's pen, ON ITS BASELINE. Outlines are font units, y UP. Text indices
(TextIndex, TextStart, TextEnd, MissingCharacter.TextIndex) are UTF-16
indices into the .NET string (a character beyond U+FFFF: its high
surrogate's index).

THE FONT
  Font.FromBytes(byte[]) / FromCollection(byte[], int index) /
      FromStream(Stream) / FromFile(path)   .ttf / .otf (a .ttc: face 0 or
      face index); the bytes are copied; a variable font is used at its
      DEFAULT instance. ArgumentException (empty), InvalidDataException (not
      a font, face not there, no glyphs) - the message says what to pass.
  font.Id (long, unique in the process: the atlas's key) / FamilyName /
      UnitsPerEm / GlyphCount; one Font per font file, handed to everything
      that draws with it (reading the bytes again makes another font).
      Use a font from one thread at a time.
  font.GetMetrics(size) -> FontMetrics(Size, Ascent, Descent, LineGap,
      LineHeight, CapHeight, XHeight)   pixels, all >= 0; LineHeight =
      Ascent + Descent + LineGap; cap 0.7 em / x 0.5 em when the font gives none
  font.GlyphForChar(Rune or char) -> int? / HasChar(...) / GlyphAdvance(id, size)
  font.MissingCharacters(text) -> MissingCharacter(TextIndex, Rune Character)
      list, without shaping (control and default-ignorable characters never
      count)

SHAPING AND MEASURING
  font.ShapeText(text, size, ShapingOptions = null) -> ShapedText
      ONE line: kerning, ligatures, contextual forms, marks. Split lines
      first (MeasureText, the atlas and paragraphs do).
  ShapingOptions { Kerning = true, LetterSpacing = 0 }   (pixels after every
      cluster - a character, or what a ligature or a mark joins)
  ShapedText: Size, Glyphs, Width, RightToLeft, Missing
  ShapedGlyph(GlyphId, X, Y, Advance, TextIndex, IsMissing)   drawing order,
      x from the line's start, y DOWN from the baseline (marks above a letter
      negative)
  font.MeasureText(text, size, options = null) -> TextMetrics: Size, Width
      (the widest line's ADVANCE: a trailing space counts, an overhang does
      not), Height (Ascent + Descent + (LineCount - 1) * LineHeight), Ascent,
      Descent, LineGap, LineHeight, LineCount, LineWidths. Lines break at \n
      (a \r before it is dropped).
  A missing character is glyph 0 with the .notdef glyph's own advance (else
  the space's, else half an em) and is in Missing. Default-ignorable
  characters (zero-width joiners, variation selectors, the soft hyphen) are
  invisible and take no room. A line whose first strong character is
  right-to-left (Hebrew, Arabic) is laid out right to left (RightToLeft),
  its glyphs in drawing order.

OUTLINES AND RASTERISING
  font.GetGlyphOutline(glyphId) -> GlyphOutline: Commands (OutlineCommand:
      Kind (OutlineCommandKind) MoveTo / LineTo / QuadTo / CurveTo / Close,
      Point, Control1, Control2), Bounds (OutlineBounds? MinX, MinY, MaxX, MaxY; null = no ink)
      font units, y up, unhinted; kept once read
  GlyphOutline.FromCommands(commands) / BoundsOf(commands) / Empty
      (OutlineCommand.MoveTo(x, y), LineTo, QuadTo, CurveTo, Close())
  GlyphRasterizer.RasterizeGlyph(font, glyphId, size, offsetX = 0)
  GlyphRasterizer.RasterizeOutline(outline, unitsPerEm, size, offsetX = 0)
      -> GlyphBitmap   COVERAGE, one byte a pixel (0 nothing .. 255 inside),
      non-zero winding (overlapping contours once, a reversed one a hole),
      exact horizontal coverage on 16 sub-lines a pixel row; offsetX moves the
      pen by a fraction of a pixel. Empty for no ink, a size that is not a
      positive number, or one above GlyphRasterizer.MaxRasterSize (2048 px).
  GlyphBitmap(Width, Height, Left, Top, Coverage, At(x, y), IsEmpty)
      its top-left corner is Left pixels right of the pen and Top pixels DOWN
      from the baseline (negative above it); ONE EMPTY PIXEL round the ink,
      so a filtered quad fades to nothing. new GlyphBitmap(...) for your own.
  GlyphRasterizer.RasterizeParagraph(font, paragraph, padding = 1)
      the whole paragraph in one bitmap at its EXACT glyph places (what
      text textures upload); Left / Top place it relative to the origin.

THE GLYPH ATLAS: STRINGS AS QUADS
  var atlas = new GlyphAtlas(options = null);   CPU only; you upload it
  GlyphAtlasOptions { Width = 512, Height = 512, MaxWidth = 2048, MaxHeight =
      2048, Padding = 1, Format = AtlasPixelFormat.Rgba8, SubpixelPositions = 1 }
      (sizes at least 16, Max at least the start, steps taken as 1 to 4; a
      size whose pixel buffer no .NET array can hold is refused at the start
      - ArgumentOutOfRangeException - and reported as Full when growing)
  AtlasPixelFormat.Rgba8 (white, STRAIGHT alpha = coverage; empty texels white
      at alpha 0 - for SpriteBatch's default AlphaBlend and a tint) /
      Rgba8Premultiplied (coverage in all four; BlendPreset.PremultipliedAlpha)
      / Alpha8 (one byte, an R8 texture for a shader of your own); bytes per
      texel: format.BytesPerPixel() (AtlasPixelFormats);
      format.BytesPerPixel()
  TextQuads quads = atlas.LayoutText(font, "Score: 1200", 24f, options = null)
      every line shaped, every glyph with ink rasterised and packed the FIRST
      time it is asked for, then taken from the atlas
  TextQuads: Size, Quads, Lines, Metrics (TextMetrics), Missing,
      HasMissingCharacters, InkBounds() -> (Left, Top, Right, Bottom)?
  GlyphQuad(Source AtlasRect, X, Y, Width, Height, GlyphId, TextIndex, Line,
      IsMissing)   Source in texels; X, Y the top-left corner to draw at,
      pixels from the origin (whole numbers); Width, Height = the source's
      (draw 1:1 for crisp text). A glyph without ink (a space) has no quad.
  TextLine(TextStart, TextEnd, Width, Baseline, FirstQuad, QuadCount,
      RightToLeft)   Baseline: pixels DOWN from the first line's (whole)
  AtlasRect(X, Y, Width, Height): IsEmpty, Union, Uv(atlasW, atlasH),
      ToRectangleF(); AtlasGlyph(Rect, Left, Top)
  atlas.Glyph(font, glyphId, size) / GlyphAtStep(font, glyphId, size, step)
  atlas.InsertBitmap(GlyphBitmap)   packs a bitmap YOU rasterised; keep the
      AtlasGlyph under a key of your own (the atlas keeps none for it)
  atlas.Clear()   forget every glyph (lay every text out again)
  atlas.Width / Height / Format / Pixels (ReadOnlySpan<byte>) / GlyphCount /
      Revision / Options (a copy)
  GlyphAtlasException: Error (GlyphAtlasError.InvalidSize | GlyphTooLarge |
      Full), Size, Width, Height, MaxWidth, MaxHeight, Glyphs; the message
      says what to do (Full: Clear() it and lay out again, or allow a larger
      atlas)
THE SUBPIXEL POLICY. Baselines are rounded to whole pixels, and so are pen
positions (SubpixelPositions 1, the default) - or rounded to the nearest of
2, 3 or 4 horizontal steps, each step a glyph of its own in the atlas
(sharper spacing in small text, more entries). Vertical positions are never
subpixel. Text is crisp when its ORIGIN is on a whole pixel and it is drawn at
the size it was laid out at, unscaled and unrotated: lay out at the size you
draw at.
SIZE-KEYED CACHING. The atlas keeps each glyph once per (font, glyph, size,
subpixel step); sizes are taken to the nearest 1/64 pixel. Every new size adds
a full set of glyphs: draw text that grows or shrinks over time at one size
and scale its quads. Keep the TextQuads while the string and size stay the
same instead of laying out every frame.
GROWTH. The atlas grows (taller first, then wider, doubling) up to its
maximum without moving a placed glyph, so quads laid out earlier stay right.
THE UPLOAD (the atlas never needs a GPU):
  GpuTexture texture = atlas.CreateTexture(gpu, label = null)   the atlas's
      size and TextureFormat (RGBA8Unorm; R8Unorm for Alpha8), one mip level,
      every texel written, the dirty region taken
  atlas.UploadTo(texture) -> bool   writes and takes the dirty region (false:
      nothing to do); InvalidOperationException, nothing written, when the
      texture's size or format does not fit - after a GROWTH make the
      texture again (batch.Forget(old); old.Dispose())
  atlas.TakeDirty() -> AtlasRect? / DirtyRegion / MarkAllDirty() /
      RegionPixels(rect) -> byte[] / CopyRegionPixels(rect, Span<byte>)
      for your own uploads
DRAWING:
  batch.Begin(pass);                       // AlphaBlend for Rgba8
  batch.DrawText(texture, quads, new Vector2(20, 40), Color4.White);
  batch.End();
  WHAT THE CALLER DOES: the place (the origin), the alignment of a
  LayoutText line (draw quads [FirstQuad, FirstQuad + QuadCount) with the
  origin moved by -Width / 2 or -Width), the colour (the tint), rotation and
  scale (a batch transform; the glyphs are then filtered).

PARAGRAPHS: WRAPPED IN A BOX, ALIGNED, LIMITED, SHRUNK TO FIT
  Paragraph paragraph = font.LayoutParagraph(text, 18f, new ParagraphOptions
      { Width = 300f, Align = TextAlign.Center });
  ParagraphOptions { Width = +Infinity (wraps nothing), Align = Left,
      BreakAnywhere = false, MaxLines = null, MaxHeight = null, Shaping }
      Width 0, negative or NaN is taken as 0 (one cluster a line);
      BreakAnywhere also breaks between any two clusters (scripts written
      without spaces); MaxLines / MaxHeight (from the box's top - Ascent above
      the first baseline - to the last line's descent) CUT the rest
  TextAlign.Left | Right | Center   each line moves right by 0, the space
      left over or half of it (never negative); with no width, within the
      widest line
  WRAPPING: lines break at \n and wrap AFTER A RUN OF SPACES so that none is
  wider than the box, measured with the font's REAL shaping (each line is
  shaped on its own; its width is that shaping's). Spaces at a line's end
  never count towards its width or alignment, and the next line starts after
  them. A word wider than the box alone is BROKEN INSIDE ITSELF as a last
  resort (LineEnd.WordBroken; every line holds at least one cluster). No
  hyphenation. A no-break space (U+00A0) never wraps.
  Paragraph: Size, BoxWidth, Align, Glyphs, Lines, ContentWidth, Height,
      Ascent, Descent, LineHeight, Truncated, TextEnd, Missing,
      HasMissingCharacters, Fits() (nothing cut, no word broken, no line wider
      than the box), LineGlyphs(line)
      ORIGIN: x from the box's LEFT EDGE, y DOWN from the FIRST BASELINE; the
      box's top is Ascent above it (box top-left at (left, top): origin
      (left, top + Ascent)); Height = Ascent + Descent + (lines - 1) *
      LineHeight (0 with no line); Truncated: cut by MaxLines / MaxHeight;
      TextEnd: one past the last index laid out (where an ellipsis would go);
      an empty text is one empty line
  ParagraphLine(TextStart, TextEnd, NextStart, Width, X, Baseline,
      FirstGlyph, GlyphCount, RightToLeft, End)   TextEnd excludes the spaces
      at the line's end and the \n; X the alignment's shift
  LineEnd.TextEnd | LineBreak | Wrapped | WordBroken
  ParagraphGlyph(GlyphId, X, Y, Advance, TextIndex, Line, IsMissing)   the
      EXACT, UNROUNDED place (alignment included). For outlines: each point
      (px, py) of font.GetGlyphOutline(id) drawn at (g.X + px * s, g.Y - py *
      s), s = Size / UnitsPerEm - exactly what was measured
  atlas.ParagraphQuads(font, paragraph) -> TextQuads   the SAME layout as
      atlas quads by the subpixel policy, from the same origin, alignment
      included; one TextLine per line
  font.FitParagraph(text, minSize, maxSize, options) -> ParagraphFit(Size,
      Fits, Paragraph)   SHRINK TO FIT: the largest size (a multiple of 1/64
      px) between the two at which the whole text fits the box (its width and
      MaxLines / MaxHeight); Fits false, laid out at minSize, when it does not
      fit even there
  Lay out once while the text, size and box stay the same.

TEXT TO TEXTURE (a sign on a mesh, a HUD panel, a label that seldom changes)
  using TextTexture sign = gpu.CreateTextTexture(font, "WELCOME", 64f,
      new TextTextureOptions { Color = Color4.Yellow, Mipmaps = true,
      Srgb = true });
  gpu.CreateParagraphTexture(font, paragraph, options = null)
  TextTextureOptions { Paragraph (ParagraphOptions; null = no wrapping),
      Color (White), Premultiplied (false = STRAIGHT alpha: the colour in
      every texel, coverage x alpha as alpha - SpriteBatch's AlphaBlend; true
      for PremultipliedAlpha), Padding (1), Mipmaps (false), Srgb (false),
      Label }
  TextTexture: Texture (RGBA8, owned: Dispose it), Origin (where the text's
      origin is in the texture), Paragraph, Width, Height,
      DestinationAt(position, scale = 1) -> RectangleF (the rectangle that puts
      the text's origin on position)
  The text is rasterised at its EXACT glyph places (no snapping), covering
  the paragraph's box and all of its ink. On a model: model.SetMaterialTexture
  (material, ModelTextureKind.BaseColor, sign.Texture) right after loading (a
  BLEND, unlit material; Srgb = true for a base colour texture). For text that
  changes every frame, or many strings, use the atlas.

LABELS THAT FOLLOW 3D POINTS
  ScreenPoint p = camera.WorldToScreenPoint(world, width, height);
  if (p.InView) batch.DrawText(texture, label, new Vector2(MathF.Round(p.X -
      label.Metrics.Width / 2f), MathF.Round(p.Y)), Color4.White);
  (round the origin to a whole pixel; lay the label out once)

WHAT IS NOT HERE: hinting (outlines are unhinted), colour and bitmap glyphs
(emoji draw as their outline glyph, if any), variable-font axis values (the
default instance is used), hyphenation and justified text, vertical text, and
any system font or fallback font. Shaping is CodeBrix.Imaging's (no Indic,
Khmer or Myanmar shaping engines). Direction: a line whose first strong
character is right-to-left is laid out right to left; within a line,
CodeBrix.Imaging's layout orders runs of the other direction (the
WebPlatform crate does not reorder them).

Errors
------
GraphicsException (message carries WebGPU's validation text)
ShaderCompilationException : GraphicsException (Label, Diagnostics)
GraphicsError (Type, Message) - uncaptured errors


ADVANCED API REFERENCE
======================

Everything below is optional; it covers the rest of WebGPU in the same style.
Methods that need a device feature check it and throw
InvalidOperationException naming the feature when it is missing; ask for
features with GraphicsContextOptions.

Capabilities, adapters, limits
------------------------------
GraphicsContext
  Capabilities          GraphicsCapabilities of the DEVICE (cached)
  AdapterCapabilities   of the adapter (null without one)
  AdapterInfo           GraphicsAdapterInfo of the adapter (null without one)
  HasFeature(FeatureName / NativeFeature)          device
  AdapterHasFeature(FeatureName / NativeFeature)   adapter
  TimestampPeriod       nanoseconds per timestamp tick
  static EnumerateAdapters(GraphicsBackend = Default) -> IReadOnlyList<GraphicsAdapterInfo>
GraphicsCapabilities: Features (standard), NativeFeatures (engine), Limits,
  Has(FeatureName), Has(NativeFeature),
  static ExperimentalNativeFeatures (never enabled by this engine)
GraphicsAdapterInfo: Index, Name, Vendor, Architecture, Description, Backend,
  AdapterType, VendorId, DeviceId, Capabilities
GraphicsLimits.Undefined() -> Limits with every field "undefined"

  GraphicsContextOptions options = new GraphicsContextOptions
  {
      RequiredFeatures = { FeatureName.TimestampQuery },
      RequiredNativeFeatures = { NativeFeature.Immediates },
      RequestAdapterLimits = true,
  };

Queue and synchronisation
-------------------------
  GraphicsFrame.SubmissionIndex      set by Submit (0 for borrowed encoders)
  GraphicsFrame.Finish(label)        -> GpuCommandBuffer (validated, not submitted)
  GraphicsContext.Submit(params GpuCommandBuffer[]) / Submit(ReadOnlySpan<...>)
                                     -> submission index; each buffer runs once
  GraphicsContext.WaitForSubmission(index)   waits for that submission only
  GraphicsContext.WhenSubmittedWorkDoneAsync() -> Task (the device is polled
        on a background thread; continuations run on the thread pool)
  GraphicsContext.DestroyDevice()    frees the device now; IsLost becomes true
  GraphicsContext.GenerateReport()   -> GlobalReport (live engine objects)
  GraphicsContext.StartGraphicsDebuggerCapture() / StopGraphicsDebuggerCapture()

Buffer mapping and creation
---------------------------
  CreateMappedBuffer(size, usage)       starts mapped for writing
  CreateInitializedBuffer<T>(span, usage)  data written while mapped
  CreateIndirectBuffer<T>(span) / CreateIndirectBuffer(size)  Indirect + Storage
GpuBuffer
  MapState (tracked by the wrapper), MappedMode, MappedOffset, MappedSize
  Map(MapMode, offset = 0, size = 0 (rest))     waits; offset multiple of 8
  MapAsync(MapMode, offset, size) -> Task       polled in the background
  GetMappedRange(byteOffset, byteCount = -1) -> Span<byte> (native memory)
  GetMappedSpan<T>() / GetMappedSpan<T>(byteOffset, count = -1) -> Span<T>
  ReadMapped<T>(Span<T>, byteOffset), WriteMapped<T>(ReadOnlySpan<T>, byteOffset)
               ReadMapped (and Read<T>) copy with the C runtime's memcpy
  Unmap()      spans become invalid
  Destroy()    frees GPU memory now and disposes the wrapper
  IsWrapped
  Write/Read throw InvalidOperationException while the buffer is mapped.

Read-back copies
----------------
Every copy out of mapped GPU memory in this package - GpuTexture.ReadPixels /
ReadRgba / ReadRegion / ToImage, HeadlessRenderTarget reads, GpuBuffer.Read<T>
and ReadMapped<T>, GpuTimer results, TextureCopyLayout.UnpackRows - goes
through CodeBrix.WebGpu.Native.Interop.FastMemory (Copy(void*, void*, nuint),
CopyRows(source, sourceStride, destination, destinationStride, rowBytes,
rowCount)), which calls the C runtime's memcpy (Android libc.so, Linux
libc.so.6, macOS libSystem.B.dylib, Windows ucrtbase.dll / msvcrt.dll,
resolved once) and falls back to Buffer.MemoryCopy when none is found.
Copies under 128 bytes and overlapping ranges use the managed copy.
  Why: on some mobile GPUs (Adreno 640 measured) the host-visible read-back
  memory reads like uncached memory, and the .NET copies (Span.CopyTo,
  Buffer.MemoryCopy, Unsafe.CopyBlock, NativeMemory.Copy) run about 15 times
  slower from it than memcpy. Desktop GPUs show no difference.
  Your own code that copies out of GetMappedRange / GetMappedSpan should use
  ReadMapped<T> or FastMemory.Copy rather than a span copy or a loop.

Textures: regions, copies, clears, uploads
------------------------------------------
TextureRegion(x, y, width, height, mipLevel = 0, arrayLayer = 0, layers = 1,
  aspect = All); TextureRegion.Whole(texture, mipLevel)
TextureCopyLayout: RowAlignment (256), TightBytesPerRow, AlignedBytesPerRow,
  BufferSize, PackRows, UnpackRows (UnpackRows copies through FastMemory, so it
  is the fast way to unpack a mapped read-back range of your own)
GpuTexture
  Dimension, DepthOrArrayLayers, SampleCount (read from the native texture)
  WriteRegion(region, tightTexels)   queue write
  ReadRegion(region, Span<byte>)     waits for the GPU
  CopyTo(GpuTexture)                 GPU copy of every common mip level, submitted
  Destroy()
GraphicsFrame
  CopyBufferToTexture(buffer, offset, bytesPerRow, texture, region)
  CopyBufferToTexture(buffer, texture, mipLevel = 0, offset = 0)
  CopyTextureToBuffer(texture, region, buffer, offset, bytesPerRow)
  CopyTextureToBuffer(texture, buffer, mipLevel = 0, offset = 0)
  CopyTextureToTexture(source, region, destination, mip, x, y, layer = 0)
  CopyTextureToTexture(source, destination, mipLevel = 0)
  UploadTexture(texture, region, tightTexels)   staged in the frame, ordered
                                                with its commands
  ClearBuffer(buffer, offset = 0, size = 0 (rest))
  ClearTexture(texture, ...)     needs NativeFeature.ClearTexture

Pass options
------------
  BeginRenderPass(target, clearColor, clearDepth, in RenderPassOptions)
    RenderPassOptions (struct; reuse it): Label, Timestamps (PassTimestamps),
    OcclusionQuerySet, StencilClearValue, LoadStencil, DepthReadOnly,
    StencilReadOnly, ResolveTarget (multisample resolve), DiscardColor
  BeginComputePass(in ComputePassOptions): Label, Timestamps
  PassTimestamps(querySet, beginningIndex, endIndex); NotWritten

Queries and GPU timing
----------------------
  CreateOcclusionQuerySet(count), CreateTimestampQuerySet(count)
  CreateQuerySet(QueryType, count)
  CreatePipelineStatisticsQuerySet(count, [label,] params PipelineStatisticName[])
                       needs NativeFeature.PipelineStatisticsQuery; one 64-bit
                       value per statistic, ascending statistic order
  CreateQueryResolveBuffer(querySet)   QueryResolve buffer for every query
GpuQuerySet: Handle, Type, IsPipelineStatistics, Count, Statistics,
  ValuesPerQuery, ResolvedSize, IsWrapped
GraphicsFrame: ResolveQuerySet(set, first, count, buffer, offset = 0),
  WriteTimestamp(set, index)    needs NativeFeature.TimestampQueryInsideEncoders
  A query nothing has written resolves to 0. The library sees only its own
  writes: after you read GpuQuerySet.Handle (for raw calls), and for a wrapped
  set, write every query yourself before you resolve it - on some drivers the
  GPU otherwise waits for many seconds.
RenderPass: BeginOcclusionQuery(index) / EndOcclusionQuery(),
  BeginPipelineStatisticsQuery(set, index) / EndPipelineStatisticsQuery(),
  WriteTimestamp(set, index)    needs NativeFeature.TimestampQueryInsidePasses
ComputePass: the same statistics and timestamp methods.

GpuTimer (CreateTimer(capacity = 16); needs FeatureName.TimestampQuery)
  Pass(slot) -> PassTimestamps  measure a whole pass
  WriteStart / WriteEnd(GraphicsFrame | RenderPass | ComputePass, slot)
  Resolve(frame)                once per frame, outside passes, then submit
  TryReadMilliseconds(Span<double>) (no allocation) / ReadMilliseconds()
  GetLastTicks(), QuerySet, Capacity
  A slot not written since the last Resolve reads 0.

  using GpuTimer timer = gpu.CreateTimer(2);
  RenderPassOptions timed = new RenderPassOptions { Timestamps = timer.Pass(0) };
  using (RenderPass pass = frame.BeginRenderPass(view, Color4.Black, 1f, in timed)) { ... }
  timer.Resolve(frame);
  frame.Submit();
  double[] ms = timer.ReadMilliseconds();

  On Metal (macOS) GPU timings are UNRELIABLE: a slot can read 0.0 ms, always
  for an empty pass or a slot written between commands, and now and then even
  for a pass that draws. Treat 0.0 as "no measurement" (leave it out of
  averages). Why, and what to do: LIMITS, "GPU timing on Metal".

FrameTimer (CreateFrameTimer(FrameTimerOptions = null)): frame timings that
NEVER WAIT for the GPU - CPU time per frame and GPU time per marked pass.
  using FrameTimer timer = gpu.CreateFrameTimer();
      // FrameTimerOptions { MaxPasses = 16 (1 to FrameTimer.MaxPasses),
      //                     SmoothingFrames = 30, Label = null }
  // every frame:
  timer.BeginFrame();                     // also collects arrived results
  RenderPassOptions scene = new RenderPassOptions { Timestamps = timer.Pass("scene") };
  // ... frame.BeginRenderPass(view, clear, 1f, in scene) ...
  timer.SetCount("draw calls", models.LastDrawCallCount);
  timer.EndFrame(frame);                  // after the last timed pass
  frame.Submit();                         // before the next BeginFrame
  string line = timer.Timings.ToString();
      // "cpu 1.20 ms (1.15) | gpu 2.40 ms (2.35): scene 2.00, ... | draw calls 12"
  Timings -> FrameTimings { Frame, CpuMilliseconds, CpuMillisecondsSmoothed,
  GpuAvailable, GpuFrame, GpuTotalMilliseconds, GpuTotalMillisecondsSmoothed
  (double?), Passes (PassTiming(Name, GpuMilliseconds,
  GpuMillisecondsSmoothed)), Counts }. CPU time is from BeginFrame to EndFrame
  (Stopwatch). GPU total is the SUM of the marked passes; passes marked with
  one name in a frame add up; smoothed is the mean of the last
  SmoothingFrames values. Each frame's timestamps go to one of four
  read-back buffers, mapped asynchronously at the next BeginFrame and read
  at a later one: GPU values ARRIVE A FEW FRAMES LATE (GpuFrame says which
  frame they are from); a frame that finds every buffer busy is not measured
  on the GPU. A device without FeatureName.TimestampQuery still gets a
  timer: Pass returns empty timestamps (the pass goes untimed), GpuAvailable
  is false and the line says "gpu n/a" - ask for the feature with
  GraphicsContextOptions, never require it. The model renderer's shadow
  passes and bloom's own passes are not inside your marked passes and
  cannot be timed one by one. On Metal the timestamps are unreliable (LIMITS).

Indirect drawing
----------------
Structs with the GPU layout: DrawIndirectArgs (16 bytes),
DrawIndexedIndirectArgs (20), DispatchIndirectArgs (12); fill them from C# or
from a compute shader (indirect buffers are storage buffers too).
RenderPass
  DrawIndirect(buffer, offset = 0), DrawIndexedIndirect(buffer, offset = 0)
  MultiDrawIndirect(buffer, offset, count), MultiDrawIndexedIndirect(...)
  MultiDrawIndirectCount(buffer, offset, countBuffer, countOffset, maxCount)
  MultiDrawIndexedIndirectCount(...)   need NativeFeature.MultiDrawIndirectCount
ComputePass
  DispatchIndirect(buffer, offset = 0)
  SetBindGroup(index, group, ReadOnlySpan<uint> dynamicOffsets)

Render bundles
--------------
  CreateRenderBundle(RenderTargetView target, sampleCount = 1, label)
  CreateRenderBundle(GpuRenderPipeline pipeline, label)   formats of the pipeline
  CreateRenderBundle(ReadOnlySpan<TextureFormat> colors, depthFormat, sampleCount,
                     depthReadOnly, stencilReadOnly, label)
  WrapRenderBundleEncoder(encoder, colors, depthFormat, ...)
RenderBundleBuilder : IDisposable  (mirrors RenderPass)
  SetPipeline, SetBindGroup(index, group [, offsets]), SetVertexBuffer,
  SetIndexBuffer, Draw, DrawIndexed, DrawIndirect, DrawIndexedIndirect,
  SetImmediates(bytes | in T), PushDebugGroup / PopDebugGroup /
  InsertDebugMarker (accepted; the engine drops them inside bundles),
  CommandCount, IsFinished, Finish(label) -> GpuRenderBundle
  Finish validates the commands first (a rehearsal in a throwaway pass) and
  throws GraphicsException with WebGPU's message for an invalid bundle.
GpuRenderBundle: Handle, ColorFormats, DepthFormat, SampleCount, IsWrapped
RenderPass: ExecuteBundle(bundle), ExecuteBundles(params / ReadOnlySpan)
  (state set before is not inherited and is unset afterwards)

Immediates (push constants)
---------------------------
Need NativeFeature.Immediates AND a device MaxImmediateSize (RequestAdapterLimits
or RequiredLimits). WGSL: `var<immediate> data: MyStruct;`
  RenderPipelineBuilder / ComputePipelineBuilder:
    WithImmediateSize(bytes) / WithImmediates<T>()   (builds an explicit layout
    from WithBindGroupLayouts, none when not given), WithPipelineLayout(layout)
  CreatePipelineLayout(immediateSize, label, params GpuBindGroupLayout[])
    -> GpuPipelineLayout (Handle, BindGroupLayouts, ImmediateSize)
  RenderPass / ComputePass / RenderBundleBuilder:
    SetImmediates<T>(in T value, offset = 0), SetImmediates(ReadOnlySpan<byte>, offset)
    (offset and size multiples of 4)
  GpuRenderPipeline.ImmediateSize, SampleCount; GpuComputePipeline.ImmediateSize

More pipeline state
-------------------
  RenderPipelineBuilder.WithColorTarget(format, BlendState, writeMask)
  RenderPipelineBuilder.WithStencil(front, back, readMask, writeMask)
  RenderPass.SetBlendConstant(Color4), RenderPass.SetStencilReference(uint)

Debug groups
------------
GraphicsFrame, RenderPass, ComputePass: PushDebugGroup(label), PopDebugGroup(),
InsertDebugMarker(label), DebugGroup(label) -> DebugGroupScope (a struct:
`using (frame.DebugGroup("shadows")) { ... }`). Labels are encoded on the
stack; no per-call allocation.

More shaders
------------
  CreateShaderFromSpirV(ReadOnlySpan<uint>, label)    validated and translated
  CreateShaderFromSpirVPassthrough(words, label)      driver passthrough; the
        engine this package ships does not expose the passthrough feature, so
        it throws ShaderCompilationException with the engine's message
  CreateShaderTrusted(wgsl, ShaderRuntimeChecks, label)  choose runtime checks
  CreateShaderFromGlsl(glsl, ShaderStage, label, defines)  one stage, entry main
GpuShader.Language (ShaderLanguage: Wgsl, SpirV, SpirVPassthrough, Glsl,
  Unknown), IsWrapped

Wrapping raw handles
--------------------
Every wrapper takes its OWN reference (dispose order does not matter):
  WrapBuffer(Buffer)            size and usage read from the native buffer
  WrapTexture(Texture)          shape read from the native texture; own view
  WrapTexture(Texture, TextureView, format, w, h)
  WrapSampler, WrapShader, WrapBindGroupLayout, WrapBindGroup(group, layout),
  WrapPipelineLayout, WrapRenderPipeline(pipeline, colorFormats, depth,
  samples), WrapComputePipeline, WrapQuerySet (type and count read back),
  WrapRenderBundle, WrapCommandBuffer, WrapWindowSurface(Surface)
  GraphicsFrame.WrapRenderPass(encoder, target) / WrapComputePass(encoder):
        record into a pass someone else began; End() releases only the
        wrapper's reference (the owner ends the pass)
  GraphicsContext.BeginFrame(CommandEncoder) also takes its own reference.

Native device interop
---------------------
  TryGetVulkanInfo(out VulkanDeviceInfo)   instance, physical device, device,
        queue, family/index, API version, vkGetInstanceProcAddr, extensions
  TryGetD3D12Info(out D3D12DeviceInfo)     adapter, device, queue
  MetalDevice (IntPtr), MetalCommandQueue (IntPtr; the queue the context
        submits on - borrowed, zero off Metal)
  static AdoptVulkanDevice(VulkanDeviceInfo, requiredFeatures) /
         TryAdoptVulkanDevice(...)     a context over the APPLICATION'S VkDevice
  static AdoptMetalDevice(IntPtr mtlDevice, ...) / TryAdoptMetalDevice(...)
  static TryAdoptD3D12Device(...)      always false on this engine (see LIMITS)
  IsAdopted
  CreateTextureFromVulkanImage / CreateTextureFromD3D12Resource /
  CreateTextureFromMetalTexture(handle, w, h, format, usage, mips, samples,
        [initialState,] label) -> GpuTexture with IsExternal = true
  GpuTexture: TryGetVulkanInfo(out VulkanTextureInfo), TryGetD3D12Info(out
        D3D12TextureInfo), MetalTexture
  GraphicsFrame.TransitionTexture(texture, CodebrixTextureState) -> bool

Diagnostics (static GraphicsDiagnostics)
----------------------------------------
  EngineVersion (Version), NativeApiVersion, BuildInfo (GraphicsBuildInfo:
  EngineVersion, CoreVersion, Backends, TargetTriple, Profile, ApiVersion),
  TimedWaitAnyMaxCount (always 0), LogLevel (get/set),
  SetLogCallback(Action<LogLevel, string> or null)  any thread; exceptions
  swallowed, TryGetNativeStructLayout(name, out size, out alignment)


THE FRAME MODEL
===============

  1. frame = context.BeginFrame()            (or BeginFrame(encoder))
  2. pass  = frame.BeginRenderPass(target, clearColor, clearDepth)
  3. record: raw pass calls, sprite batches, mesh renderers - any mix, any
     number of Begin/End pairs per pass and passes per frame
  4. pass.End() (or dispose)
  5. frame.Submit()

Queue writes (buffer and texture uploads, the batches' vertex and uniform
data) land before the NEXT submit, ahead of the commands recorded in the
frame. The sprite batch and mesh renderer therefore keep every Begin/End's
data in its own region of their buffers, reset when a frame with a new Id
starts. Use one GraphicsFrame per encoder, and submit a frame before starting
the next one.


SHARING A DEVICE WITH CODEBRIX.WEBGPU.SKIA
==========================================

The Graphics package has no SkiaSharp types and does not reference
CodeBrix.WebGpu.Skia (nor does Skia reference Graphics). Both build on
CodeBrix.WebGpu.Native, which defines two small sharing contracts:

  IWebGpuDeviceSource   Instance, Adapter, Device, Queue, Backend,
                        HasUncapturedErrorHandler
                        (WebGpuSkiaDevice and GraphicsContext implement it -
                        so a context can be passed wherever a device source is
                        taken, e.g. CodebrixDeviceHandoff for native modules)
  IWebGpuTextureTarget  Texture, TextureView, Format, Width, Height,
                        SampleCount, Usage, IsInWebGpuPass,
                        BeginWebGpuPass(), EndWebGpuPass()
                        (WebGpuSkiaTarget implements it)

Graphics accepts them - one call each:

  GraphicsContext.Wrap(IWebGpuDeviceSource)
        same as Wrap(Device, Queue, Instance, Adapter) with the source's
        handles: own references, dispose in either order, no callbacks;
        HasUncapturedErrorHandler follows the source
  context.BeginFrame(IWebGpuTextureTarget, GpuTexture depth = null)
        opens the target's WebGPU pass and records into its encoder;
        frame.Target = the target's view with the depth attached;
        frame.Submit() ends the target's pass (the target submits);
        disposing an unsubmitted frame ends it too
  frame.BeginRenderPass(Color4? clear, float? clearDepth = 1f)
        a pass into frame.Target (frames started on a texture target)
  RenderTargetView.From(IWebGpuTextureTarget, GpuTexture depth = null)
        the target's view (raw handles, no references taken)
  context.BeginMultisampledFrame(IWebGpuTextureTarget, GpuTexture
        multisampledColor, GpuTexture multisampledDepth = null)
        a MULTISAMPLED frame on the target: the shared texture stays
        single-sampled and owned by the other library; the passes draw into
        your 4-sample textures (CreateMultisampledTexture with the target's
        size and format; a depth format for the depth) and every pass
        resolves into the shared texture. frame.Target =
        RenderTargetView.FromMultisampled(target, color, depth). Works on
        every WebGpuSkiaTarget tier (zero copy, GPU copy, readback,
        headless). The resolve REPLACES the shared texture's pixels: what
        SkiaSharp drew before the frame is not kept - draw the WebGPU picture
        first (its first pass clearing) and the Skia overlay after Submit.
  context.WrapTexture(IWebGpuTextureTarget, label)
        sample / copy the target's texture (own references)
  frame.TextureTarget, context.HasUncapturedErrorHandler

  WebGpuSkiaDevice skia = WebGpuSkiaDevice.Create();
  GRContext grContext = skia.CreateGrContext();
  GraphicsContext gpu = GraphicsContext.Wrap(skia);
  WebGpuSkiaTarget target = WebGpuSkiaTarget.Create(skia, grContext, w, h);
  GpuTexture depth = gpu.CreateDepthTexture(w, h);

  using (GraphicsFrame frame = gpu.BeginFrame(target, depth))
  {
      using (RenderPass pass = frame.BeginRenderPass(Color4.Black)) { ... }
      frame.Submit();                 // ends the target's pass
  }
  // SkiaSharp may now draw on target.Surface.Canvas, on the same pixels.

Rules of the texture target:
  * EVERY use of the target's texture (render into it, copy it, sample it)
    happens inside one of its passes - i.e. inside a frame from
    BeginFrame(target). Between passes the texture belongs to SkiaSharp.
  * To draw the target onto a window surface (one full-screen sprite), wrap
    it once (gpu.WrapTexture(target)) and render into the surface's view
    inside a BeginFrame(target) frame:
        using (GraphicsFrame frame = gpu.BeginFrame(target))
        using (RenderPass pass = frame.BeginRenderPass(surfaceView, Color4.Black, null)) ...
  * A new size means a new target (and a new depth texture and wrapper).
  * The target owns, finishes and submits the encoder, so validating it is
    the target's job. WebGpuSkiaTarget validates before submitting: invalid
    commands make frame.Submit() throw the target's
    WebGpuSkiaValidationException (nothing submitted; the target takes the
    next frame). Another IWebGpuTextureTarget implementation may not check.

The Skia device installs the uncaptured-error callback for the shared device
(HasUncapturedErrorHandler is true for WebGpuSkiaDevice.Create): read errors
with skia.TakeUncapturedErrors(); the wrapped Graphics context receives none.
A device the Skia package ADOPTED reports false: uncaptured errors are only
logged by the engine.

The raw-handle path still works: Wrap(Device, Queue, Instance, Adapter),
BeginFrame(target.BeginWebGpuPass()) ... target.EndWebGpuPass().


NATIVE MODULES
==============

Native code (Rust, C, C++) can work on the context's device and record into
a frame: CodeBrix.WebGpu.Native ships the C headers, a function table and two
versioned hand-off structs for it (its AGENT-README, NATIVE MODULES, has the
linking rules per operating system and the load-order rule).

  * The device: hand a module the context's raw handles (gpu.Instance,
    gpu.Adapter, gpu.Device, gpu.Queue - each `.Handle`), or, when the device
    came from an IWebGpuDeviceSource (GraphicsContext.Wrap(source)), fill
    the hand-off from that source: CodebrixDeviceHandoff.Fill(source, p).
    The context keeps owning the handles; a module that keeps one longer
    takes its own reference (*AddRef) of it AND of the device: a reference of
    the queue or a texture alone does not keep the device alive.
  * A frame: between passes, frame.Encoder is the encoder a module records
    into (no render or compute pass of yours may be open). On a texture
    target frame, CodebrixFrameHandoff.Fill(target, frame.Encoder, p)
    describes the target and that encoder in one struct.
  * Uncaptured errors: gpu.HasUncapturedErrorHandler false (adopted devices,
    sources without a handler) means a module's uncaptured error is only
    logged - the module wraps object creation in error scopes.
  * Validation happens where the frame is finished: frame.Submit() throws
    GraphicsException for invalid module commands too (texture target
    frames: the target's own check).


COMPLETE EXAMPLES
=================

Headless lit cube:

  using System.Numerics;
  using CodeBrix.WebGpu.Graphics;

  using GraphicsContext gpu = GraphicsContext.Create();
  using HeadlessRenderTarget target = gpu.CreateHeadlessTarget(256, 256);
  using Mesh cube = gpu.CreateMesh(MeshShapes.Cube(2f));
  using MeshRenderer meshes = new MeshRenderer(gpu);
  LitMaterial red = meshes.CreateMaterial(Color4.Red);
  Camera camera = new Camera { Position = new Vector3(3, 2, 4) };
  using (GraphicsFrame frame = gpu.BeginFrame())
  {
      using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
      {
          meshes.Begin(pass, camera, new SceneLighting());
          meshes.Draw(cube, red, Matrix4x4.Identity);
          meshes.End();
      }
      frame.Submit();
  }
  byte[] rgba = target.ReadRgba();

Many instances in one draw:

  Matrix4x4[] worlds = new Matrix4x4[1000];
  for (int i = 0; i < worlds.Length; i++)
      worlds[i] = Matrix4x4.CreateTranslation(i % 32, 0, i / 32);
  meshes.DrawInstanced(cube, red, worlds);       // between Begin and End

Animated glTF instances (each plays its own clip; the clips are shared):

  using Model archer = gpu.LoadModel("character-archer.glb");
  using ModelRenderer models = gpu.CreateModelRenderer();
  ModelInstance[] crowd = new ModelInstance[500];
  for (int i = 0; i < crowd.Length; i++)
  {
      crowd[i] = archer.CreateInstance(Matrix4x4.CreateTranslation(i % 25, 0, i / 25));
      crowd[i].Animation.Play(i % 2 == 0 ? "walk" : "idle", AnimationLoopMode.Loop, 1f, i * 0.1f);
  }
  crowd[0].Animation.ClipFinished = state => state.Player.Play("idle");   // cache delegates
  // later: crowd[0].Animation.CrossFade("attack-melee-right", 0.2f, AnimationLoopMode.Once);
  // per frame:
  AnimationPlayer.UpdateAll(crowd, deltaSeconds);
  models.Begin(pass, camera, lighting);
  foreach (ModelInstance archerInstance in crowd) models.Draw(archerInstance);
  models.End();                                // 2 instanced draws for all 500

Image-based lighting with a sky background, HDR path:

  using EnvironmentMap hall = gpu.CreateEnvironment("small_cathedral_1k.hdr");
  using SkyboxRenderer sky = gpu.CreateSkyboxRenderer();
  using ToneMapper toneMapper = gpu.CreateToneMapper();
  toneMapper.Operator = ToneMapOperator.KhronosPbrNeutral;
  using HeadlessRenderTarget hdr = gpu.CreateHeadlessTarget(w, h, TextureFormat.RGBA16Float);
  SceneLighting lighting = new SceneLighting { Environment = hall, LightIntensity = 0f };
  using (GraphicsFrame frame = gpu.BeginFrame())
  {
      using (RenderPass pass = frame.BeginRenderPass(hdr.View, Color4.Black))
      {
          models.Begin(pass, camera, lighting);
          models.Draw(instance);
          models.EndOpaque();                        // opaque and alpha-tested parts
          sky.Draw(pass, camera, lighting);          // after the opaque models
          models.EndBlended();                       // blended parts over the sky
      }
      toneMapper.Apply(frame, hdr.Color, finalView); // then HUDs into finalView
      frame.Submit();
  }
  // no HDRI: leave Environment null - the procedural default sky lights the
  // models; your own sky: gpu.CreateProceduralSky(new ProceduralSkyOptions
  // { SunDirection = lighting.LightDirection, Turbidity = 4f })

Compute: double every element of a storage buffer:

  const string Wgsl = @"
  @group(0) @binding(0) var<storage, read_write> values: array<u32>;
  @compute @workgroup_size(64) fn main(@builtin(global_invocation_id) id: vec3<u32>) {
      if (id.x < arrayLength(&values)) { values[id.x] = values[id.x] * 2u; }
  }";
  using GpuShader shader = gpu.CreateShader(Wgsl);
  using GpuComputePipeline pipeline = gpu.CreateComputePipeline(shader).Build();
  using GpuBindGroupLayout layout = pipeline.GetBindGroupLayout(0);
  using GpuBuffer data = gpu.CreateStorageBuffer<uint>(new uint[] { 1, 2, 3 });
  using GpuBindGroup group = gpu.CreateBindGroup(layout, BindingEntry.ForBuffer(0, data));
  using (GraphicsFrame frame = gpu.BeginFrame())
  {
      using (ComputePass pass = frame.BeginComputePass())
      {
          pass.SetPipeline(pipeline);
          pass.SetBindGroup(0, group);
          pass.Dispatch(1);
      }
      frame.Submit();
  }
  uint[] doubled = data.Read<uint>();            // 2, 4, 6

A window from any toolkit (X11 shown; Wayland, Win32, Metal, Android alike):

  NativeWindowSource source = NativeWindowSource.FromXlib(display, windowId);
  using GraphicsContext gpu = GraphicsContext.Create(new GraphicsContextOptions { CompatibleWindow = source });
  using WindowSurface surface = gpu.CreateWindowSurface(source);
  surface.Configure(pixelWidth, pixelHeight);
  // per frame:
  if (surface.TryAcquire(out RenderTargetView view) == SurfaceAcquireResult.Ready)
  {
      using (GraphicsFrame frame = gpu.BeginFrame())
      {
          using (RenderPass pass = frame.BeginRenderPass(view, Color4.Black)) { ... }
          frame.Submit();
      }
      surface.Present();
  }
  // on a window size change: surface.Resize(newPixelWidth, newPixelHeight);

  On macOS give the surface a CAMetalLayer (a layer-backed view's Metal
  layer); on Windows the HWND and the module's HINSTANCE; on Wayland the
  wl_display and wl_surface; on Android the ANativeWindow.


PER-PLATFORM BACKENDS
=====================

  Linux, Android    Vulkan
  Windows           Direct3D 12 or Vulkan (GraphicsBackend.Default lets the
                    platform choose; ask for one explicitly with the option)
  macOS             Metal
  GraphicsBackend.OpenGL where the platform's native library carries it.


LIMITS
======

  * Creating or configuring a window surface with handles that do not belong
    together is FATAL in the native library (the process ends). The library
    checks sizes, formats and present modes against the surface's
    capabilities first; it cannot check the handles themselves.
  * A device whose owner installed no uncaptured-error callback only logs an
    uncaptured validation error (HasUncapturedErrorHandler is false). Devices
    created by GraphicsContext.Create and by WebGpuSkiaDevice.Create always have one; object creation through this
    library always runs inside an error scope.
  * A frame on a shared texture target (BeginFrame(IWebGpuTextureTarget)) or
    on any borrowed encoder is submitted by the encoder's owner, so only the
    owner can check it. WebGpuSkiaTarget does (frame.Submit() rethrows its
    WebGpuSkiaValidationException; nothing is submitted); an owner that
    submits unchecked gets a validation error of the device instead.
  * GpuTexture.Write / CreateTextureFromRgba generate mipmaps on the CPU, for
    RGBA8 / BGRA8 only (a box filter on the stored bytes); image loading and
    GraphicsContext.GenerateMipmaps generate them on the GPU (sRGB-correct).
  * Images are decoded to 8 bits per channel (16-bit PNG/TIFF lose precision).
    Animated formats: GIF and JPEG XL. CodeBrix.Imaging decodes APNG as its
    first frame and refuses animated WebP (InvalidDataException).
  * MeshRenderer lighting is computed in the target's own colour space (no
    sRGB conversion unless you choose sRGB formats yourself). ModelRenderer
    shades in linear space and encodes for 8/10-bit UNORM targets itself.
  * Not thread-safe: one context per thread. Task-returning members
    (WhenSubmittedWorkDoneAsync, MapAsync) complete on the thread pool.
  * Submitting invalid commands: GraphicsFrame.Submit / Finish validate and
    throw GraphicsException; nothing is submitted. Submitting work that uses a
    buffer while it is mapped, or a destroyed buffer or texture (Destroy), is
    an uncaptured validation error and the work does not run.
  * AFTER A DEVICE LOSS (IsLost). The engine frees the buffers and textures of a
    lost or destroyed device, mapped ones included. Every read-back (Read,
    ReadPixels, ReadRegion, ReadRgba, GpuTimer), Map, GetMappedRange and
    everything built on it, CreateMappedBuffer, CreateInitializedBuffer and
    UploadTexture throw GraphicsException; a MapAsync task faults with one; a
    FrameTimer gets no more GPU times, without an error. A span taken from
    GetMappedRange BEFORE the loss is dead: using it can end the process, so ask
    again after every call that waits for the GPU. Dispose works as always. The
    VkImage GpuTexture.TryGetVulkanInfo returned survives until that GpuTexture is
    disposed: dispose it only when your own GPU work on the image has finished.
  * AFTER DISPOSE. Releasing the last reference of a WebGPU device destroys
    it, and GraphicsContext.Dispose releases the context's. After it:
      - a Device handle you copied from the context must not be passed to any
        function, unless you called Native.WebGpu.DeviceAddRef on it before
        (or another owner still holds one, as with Wrap). With your own
        reference it keeps working until your own DeviceRelease, but its
        uncaptured errors reach nobody any more: use error scopes;
      - without one, a queue, buffer or texture you still hold does nothing
        any more; the engine's log says "Parent device is lost". The context
        does not track raw objects: release them before you dispose it;
        releasing them later is safe and still needed;
      - Dispose waits for the submitted GPU work when it drops the last
        reference. A task of WhenSubmittedWorkDoneAsync or MapAsync that is
        still open holds its own reference until it completes, and the device
        is then destroyed on a thread-pool thread: await such tasks first;
      - the application's own device behind an adopted context (IsAdopted), and
        the images wrapped from it, are untouched. Dispose the context before
        you destroy that device.
    The full rules are in the guide of CodeBrix.WebGpu.Native, DEVICE LIFETIME.
  * RenderBundleBuilder.Finish rehearses the commands in a throwaway pass and
    throws when they are invalid.
  * A context that adopted a native device (IsAdopted) has no uncaptured-error
    handler: object creation is still checked, but any other uncaptured error
    is only logged by the engine.
  * Not offered by the library, because the engine this package ships cannot
    do it or because the library has its own way:
      - setting a label after creation (every *SetLabel function): labels go
        through the creation methods' label parameters;
      - shader compilation info (diagnostics come from the creation methods'
        ShaderCompilationException instead);
      - asynchronous pipeline creation (pipelines are built synchronously);
      - waiting on futures (WaitAny) and the device-lost future: use
        WhenSubmittedWorkDoneAsync, MapAsync, WaitForSubmission and the
        DeviceLost event;
      - the buffer map-state query and read/write of a mapped range by copy:
        GpuBuffer tracks MapState itself and offers ReadMapped / WriteMapped;
      - instance features and WGSL language-feature queries;
      - the device's adapter info (use AdapterInfo, read from the adapter);
      - the texture-binding view dimension query;
      - external textures (no creation path).
  * Destroying a query set early is not offered: on this engine it would free
    nothing before the release. Dispose it instead.
  * GPU timing on Metal (macOS) is unreliable - GpuTimer, timestamp query
    sets, PassTimestamps and WriteTimestamp. Nothing fails or crashes and
    rendering is unaffected; the timestamps themselves go missing. Why: Metal
    takes GPU timestamps only where the GPU supports sampling, and Apple GPUs
    sample only at the boundaries of a pass's stages, not between draws or
    dispatches. So NativeFeature.TimestampQueryInsidePasses is not offered
    there (nor is PipelineStatisticsQuery, which wgpu's Metal backend does not
    implement), and the engine (wgpu 29)
    writes a render pass's timestamps at the start of its vertex stage and
    the end of its fragment stage. Measured on an Apple M2 Pro (2026-10-27):
      - a render pass with NO draws never gets its end timestamp (the raw
        tick resolves to 0), so timing an empty pass always reads 0.0 ms;
      - a timestamp written BETWEEN commands (GraphicsFrame.WriteTimestamp,
        GpuTimer.WriteStart / WriteEnd on a frame) cannot be sampled where it
        is written; the engine moves it to the next pass or to a placeholder
        copy pass, which Metal does not reliably sample (the engine's own
        Metal layer documents that Metal skips timestamps of a copy pass
        that copies nothing). Around an empty pass such a slot read 0.0 ms
        every time;
      - INTERMITTENTLY, a timed pass that really draws read 0.0 ms when it
        ran right after other timestamp work on the same device (about one
        run in three); alone it never did. The cause is not identified; it
        happens with and without this repository's native fixes.
    Not seen on Vulkan: the same tests (GpuTimerTests, GpuQuerySetTests) pass
    on Linux.
    What the API gives you: GpuTimer returns 0.0 ms for any slot whose start
    tick is 0 or whose end tick is not after its start - never a negative or
    huge value. Raw ticks (GpuQuerySet resolves, GpuTimer.GetLastTicks) are 0
    where a timestamp was not written: check end > start before subtracting,
    or the unsigned subtraction wraps to an enormous number.
    What to do: treat 0.0 as "no measurement" and leave it out of averages;
    time whole passes that do real work (GpuTimer.Pass(slot)) rather than
    slots between commands; never drive behaviour (dynamic resolution,
    quality levels) from a single reading - use a filtered average of the
    non-zero ones.
  * Adopting an existing Direct3D 12 device is impossible on this engine:
    TryAdoptD3D12Device always returns false with the reason. Create the
    context on Direct3D 12 and share it the other way (TryGetD3D12Info).
  * Experimental native features (GraphicsCapabilities.ExperimentalNativeFeatures)
    can never be enabled; requiring one fails the device request.
  * Wrapped textures created over native images start "undefined" on first
    use; the engine tracks initialisation per texture object, so a read of a
    texture object that was never written returns zeros.
  * Debug groups and markers inside render bundles are dropped by the engine.
  * A render pass has one colour attachment, or none on a depth-only target
    (RenderTargetView.FromDepth); several colour attachments (multiple
    render targets) are not offered.
  * Frustum culling is off by default and conservative: its bounds hold the
    model's own clips, not poses set by hand or moved by your shaders
    (NeverCull). Picking (Ray, ScreenToRay) tests boxes, not triangles.
  * Local lights: at most SceneLighting.MaxLocalLights per Begin/End pair;
    model renderer only; no shadows from point lights, no cookies, no area
    lights.
  * Shadows: the sun's over one region (outside it, and beyond the cascades'
    reach, nothing is in its shadow); at most
    SceneLighting.MaxShadowedSpotlights spotlights cast per pair; no shadows
    from the additional directional lights or point lights; the ambient and
    image-based light are never shadowed; the bias is fixed. Shadow passes
    cannot be timed with the pass timestamps (they run in the renderer's
    own frame).
  * Level of detail: the application makes the simpler models; one
    LodInstance follows one camera; blended parts in a cross-fade are a
    little less opaque at mid-fade; the first fade of an object compiles its
    dithered variants.
  * Effects: bloom only on a float scene texture (the HDR path) and on the
    resolved picture; glows and particles have hard edges where they meet
    surfaces (no soft-particle depth read), light nothing, and particles are
    not sorted, do not collide and cannot be rewound (Reset starts over);
    lit particles read only the key light and the ambient.
  * Text: sizes above GlyphRasterizer.MaxRasterSize (2048 px) are not
    rasterised; an atlas holds glyphs up to its MaxWidth x MaxHeight and is
    then full (GlyphAtlasException); fonts are used at their default instance,
    unhinted. TrueType and OpenType files (and collections) are the formats
    the text tests cover; for a WOFF / WOFF2 file, which CodeBrix.Imaging
    reads, characters are looked up through the layout instead of the
    character map.
  * Water: the surface only on a HeadlessRenderTarget with Depth32Float depth
    (a window surface or a shared texture cannot be read - draw into a
    headless target and tone map onto the window); TRANSLUCENT THINGS UNDER
    THE WATER ARE HIDDEN (drawn after the capture, behind the water's depth:
    make them opaque or alpha-tested); no planar reflection (what is
    off-screen, behind the camera or hidden falls back to the environment;
    the water is not reflected in itself; a reflection can be cut off
    raggedly at an object's edge); no spotlight shadows on the water (only
    the sun's); a surface, not a fluid (no splashes, spray, foam or breaking
    waves; a flow carries the detail of the whole surface one way); level
    water only; the camera above the water; screen-space refraction (nothing
    beyond the screen's edge); caustics only through the water; a finite
    plane. The wave field cannot be rewound; open-water waves are deep-water
    waves that pass through islands.
  * Multisampling: 1 or 4 samples only; multisampled textures are never
    copied or read back (HeadlessRenderTarget.ReadDepth throws at 4 samples);
    a multisampled frame on a shared texture target replaces its pixels.
  * Environments: OpenEXR is not read (convert to Radiance .hdr); panorama
    values above 65504 are clamped (RGBA16Float); building one takes tens
    of milliseconds of GPU work (build at load time, not per frame); the
    environment is static (no per-frame capture of the scene, no
    reflection probes or parallax correction). The ToneMapper samples its
    source with a filtering sampler, so RGBA32Float sources (not filterable
    without a device feature) are refused by WebGPU - use RGBA16Float.


COMMON PITFALLS TO AVOID
========================

  * Mixing up the two uniform-buffer factories: CreateUniformBuffer(size)
    takes a byte SIZE; CreateUniformBufferFrom<T>(in value) uploads a VALUE
    (CreateUniformBufferFrom(64) makes a 16-byte buffer holding the number 64).
  * Drawing with a sprite batch or mesh renderer outside Begin/End, or ending
    the pass before End().
  * Starting a second GraphicsFrame on the same borrowed encoder: use one
    frame per encoder.
  * Disposing a texture a batch still draws this frame (End throws).
  * Using a raw Device, Queue, buffer or texture after GraphicsContext.Dispose
    without an own DeviceAddRef: the device is destroyed (LIMITS, AFTER
    DISPOSE).
  * Forgetting that the pass target's formats pick the pipeline: a pass with a
    depth view needs pipelines built WithDepth(sameFormat), and a 4-sample
    target needs pipelines built WithSampleCount(4) - the batch and
    renderers do this for you; your own pipelines must too (one per
    pass.Target.Formats).
  * Tone mapping (or sampling) a multisampled texture: give the tone mapper
    the HeadlessRenderTarget's resolved Color, never MultisampledColor.
  * Using BlendPreset.Additive / Multiply with a PREMULTIPLIED source (a
    render target's texels): use PremultipliedAdditive / PremultipliedMultiply.
  * Setting PreserveAlpha with a scene cleared to an opaque colour: the scene
    covers everything; clear it to Color4.Transparent (and leave the skybox
    out) so the target below shows through.
  * Uploading straight-alpha colours and blending with PremultipliedAlpha (or
    the reverse).
  * Treating RenderTargetView sizes as logical sizes: they are pixels (on a
    high-density display use the window's pixel size).
  * Reading back a Depth24Plus texture (not copyable) - use Depth32Float.
  * Expecting a device to have a feature it was not created with: features
    and limits (timestamps, immediates, MaxImmediateSize) must be requested in
    GraphicsContextOptions; the adapter merely supporting them is not enough.
  * Rows of buffer/texture copies that are not multiples of 256 bytes - use
    TextureCopyLayout.AlignedBytesPerRow, or UploadTexture / WriteRegion.
  * Using a span from GetMappedRange after Unmap, or after the device was lost
    (LIMITS, AFTER A DEVICE LOSS).
  * Resolving queries into a buffer without BufferUsage.QueryResolve, or at
    an offset that is not a multiple of 256.
  * Building a render bundle per frame: bundles are recorded once (Finish
    validates by rehearsal) and executed every frame.
  * Drawing sRGB textures (image and model loading default to sRGB) with the
    SpriteBatch or MeshRenderer into a non-sRGB target: the picture looks too
    dark. Use an sRGB target format, or load with ColorSpace = Linear /
    ColorTexturesSrgb = false. (ModelRenderer handles both target kinds; do
    not combine it with ColorTexturesSrgb = false, which double-encodes.)
  * Expecting MeshRenderer brightness from ModelRenderer: the model renderer
    is physically based (energy-conserving highlights; ambient light from
    the default sky). Light intensity 1 = a white matte surface facing
    the light shows white; raise LightIntensity / EnvironmentIntensity /
    Exposure.
  * Setting AmbientColor / AmbientGroundColor for models and seeing no
    change: they apply only with Ambient = AmbientLighting.Hemisphere; the
    default ambient is the environment (SceneLighting.Environment or the
    default sky).
  * Expecting no ambient light for models by default: a fresh SceneLighting
    lights models with the default sky too. For direct light only, use
    Ambient = Hemisphere with both ambient colours black.
  * Disposing an EnvironmentMap that a SceneLighting still names (the next
    Begin / skybox Draw throws ObjectDisposedException), or disposing
    gpu.DefaultEnvironment / gpu.BrdfLut (context-owned).
  * Building environments per frame: bake once at load time; turn them
    with EnvironmentRotation and scale them with EnvironmentIntensity.
  * Drawing the skybox first into a pass WITH a depth view and then
    expecting it behind everything - it is (it never writes depth), but
    drawing it after the opaque models is cheaper; and clearing depth to a
    value other than 1 hides it.
  * Using the panorama itself as the light while ALSO keeping the key
    light on with an HDRI that already contains the sun: the sun is counted
    twice. With an HDRI, set LightIntensity = 0 (or match the light to the
    HDRI's sun and accept the double highlight).
  * Applying exposure twice on the HDR path: SceneLighting.Exposure (model
    and skybox output) and ToneMapper.Exposure multiply.
  * Drawing sprite-batch HUDs into the RGBA16Float target before tone
    mapping (they get tone mapped too); draw them into the final target.
  * Feeding an 8-bit PNG / JPEG panorama and expecting HDR light: LDR
    panoramas are linearised sRGB, so windows and the sun clip at 1.
  * Posing an instance by writing into a span you kept: LocalTransforms and
    GetMorphWeights are read-only; change the pose with SetLocalTransform /
    SetMorphWeight(s), or write inside `using (ModelPoseEdit pose =
    instance.BeginPoseEdit()) { ... }` - the edit must END before the
    instance is drawn or its matrices are read (those throw while it is open).
  * Drawing right after Play / CrossFade without Update or Evaluate: starting
    a clip does not touch the pose, so that frame shows the previous pose
    (the rest pose for a fresh instance). Call Evaluate() once, or Update
    before drawing as usual.
  * Setting a node by hand while a playing clip animates the same property:
    the next Update overwrites it. Hand-pose nodes the clips do not animate,
    or use a higher layer / Stop the clip. Stopping a clip returns the
    properties it animated to the rest pose.
  * Keeping an AnimationState after its clip stopped or faded out: the player
    reuses state objects (check IsActive).
  * Expecting a looping clip's last key at Time == Duration: a loop wraps to
    0 there; use AnimationLoopMode.Once to hold the last frame.
  * Expecting a mirroring instance (negative scale) to vanish or look
    inside-out: model and mesh renderers flip the front-face winding for it.
  * Drawing the skybox after models.End() in a scene with glass, water or
    any other blended part (or an instance with Alpha below 1): the sky
    covers every blended pixel that has only sky behind it. Finish with
    EndOpaque(), the skybox, then EndBlended().
  * Changing a material (a factor, AlphaMode, EmissiveVertexColor,
    SetMaterialTexture) after the model was first drawn: it throws - the
    renderer read the materials when it first met the model. Change them
    right after loading; while drawing, use the renderer's
    SetMaterialTextureTransform / SetMaterialTextureOverride.
  * Expecting SetMaterialTextureTransform / SetMaterialTextureOverride to
    change one instance: they change the renderer's copy of the material, so
    every instance of that model in that renderer changes. Load the model
    once per look to animate instances differently.
  * Comparing the clear colour read back from an sRGB target with the
    linear clear value: the clear colour is encoded too.
  * Expecting FrustumCulling by default: it is off (nothing changes unless
    you ask); set models.FrustumCulling = true. Culling never changes the
    picture, so check LastCulledInstanceCount to see it work.
  * Posing an instance by hand far beyond what its clips do (or moving its
    vertices in a shader of yours) with culling on: give it NeverCull, or
    it may be culled while a part of it is in view.
  * Keeping renderer.ViewVolume after the pair: it is the renderer's own
    object, changed at the next Begin; make your own with
    CullVolume.FromCamera.
  * Expecting local lights on MeshRenderer meshes, unlit parts or the
    skybox: only the model renderer's lit parts use them. More than
    SceneLighting.MaxLocalLights in view: the least important are skipped
    for that pair (LastLocalLightCount says how many were shaded).
  * Expecting a shadow from SunShadows without Enabled: new
    SunShadowSettings() is OFF; use SunShadowSettings.Covering(min, max) (or
    set Enabled). A region much larger than the scene spreads the map's
    texels thin: blurred, blocky shadows - shrink the region or use
    cascades (WithCascades).
  * Expecting the sun's shadow with LightIntensity 0, or from an additional
    directional light: only a lit key light casts.
  * Expecting an instance with Alpha below 1, or a blended part, to cast:
    they never do (a fading object's shadow does not fade).
  * Keeping renderer.SunShadowMap's views past the frame, or disposing them:
    they are the renderer's, overwritten by its next shadow passes.
  * Recording a frame, then beginning the next frame's pairs before
    submitting it: the renderer reuses its buffers per frame, and the shadow
    passes submit at once - submit each frame first.
  * Giving OrbitController.FrameBox a model's own (model-space) bounds for
    an instance under a world matrix: pass the world-space box of its
    corners placed by World (and CullingBoundsMin/Max for an animated
    model).
  * Rebuilding the Camera every frame with OrbitController on an
    orthographic view: the zoom lives in the camera's OrthographicHeight -
    keep the camera.
  * Drawing water without this frame's CaptureScene, or into a pass that
    CLEARS (BeginRenderPass(hdr.View, Color4.Black)): the water's pass must
    LOAD colour and depth (BeginRenderPass(hdr.View, null, null)) on the
    target that was captured, after the pass with the opaque parts and the
    sky. Blended parts go after the water (models.EndBlended(pass)).
  * Calling WaveField.Update or ParticleSystem.Update twice in a frame (the
    second throws), or with the time since start instead of the frame's
    delta: each takes the delta, once per frame.
  * Expecting WaterSurface.HeightAt to include the wave field: it answers the
    open-water waves only (the field's heights live on the GPU).
  * Feeding StirPress / StirMove pixel positions: they take FIELD units
    (surface.FieldPoint(camera.ScreenToRay(...))).
  * Drawing atlas text at a fractional origin or through a scaling batch
    transform and expecting crisp glyphs: round the origin to a whole pixel and
    lay the text out at the size it is drawn at.
  * Drawing with a glyph-atlas texture made before the atlas GREW: UploadTo
    throws; make the texture again (CreateTexture) after Forget/Dispose of the
    old one. Quads laid out before a growth stay right; after Clear() they do
    not (lay out again).
  * Laying text out at a new size every frame (an animated size): every size
    is a new set of glyphs in the atlas. Lay out once and scale the quads.
  * Reading a font again for every label: each FromBytes is a new font with
    its own Id, so the atlas keeps its glyphs again. Keep one Font per file.
  * Importing CodeBrix.Imaging.Fonts and CodeBrix.WebGpu.Graphics.Text in one
    file: Font, FontMetrics, ShapedGlyph and TextMetrics become ambiguous -
    alias the one you mean.
  * Disposing a ModelTextureCache before the models that use it, or
    disposing an AnimatedTexture's frame textures (they belong to it).
  * Loading a kit model by model without a ModelTextureCache: every model
    decodes and uploads the shared colormap again.


WHAT THIS PACKAGE DOES NOT DO
=============================

  No windows, input or event loops (bring any toolkit; pass its native
  handles; the OrbitController takes the plain values its events give). No
  asynchronous pipeline compilation, futures or WaitAny, and no wrappers for
  the engine functions listed under LIMITS as not available. No scene graph or
  editor. Models: glTF 2.0 only (no FBX, OBJ, DAE or other formats, no EXR/HDR
  or KTX2/DDS textures, no mesh compression); animation is glTF node animation
  (translation, rotation, scale, morph weights, also through
  KHR_animation_pointer) with blending and cross-fades - no animation of
  materials, cameras or lights, retargeting, root-motion extraction, inverse
  kinematics or animation state machines. Environments: Radiance .hdr, JPEG XL
  and LDR panoramas and the procedural sky only (no OpenEXR, cube-map files,
  KTX2 environments, reflection probes or real-time scene capture); no
  auto-exposure or other post effects beyond bloom and tone mapping. Text: no
  hinting, no colour or bitmap glyphs (emoji), no variable-font axis values,
  no hyphenation, justified or vertical text, and no system fonts or fallback
  fonts (see TEXT). Water is a surface, not a fluid simulation (no splashes,
  foam, spray or underwater views). No shadows from point lights or the
  additional directional lights, and none from the MeshRenderer.


WORKING EXAMPLES ON GITHUB
==========================

  https://github.com/ellisnet/CodeBrix.WebGpu/tree/main/tests/CodeBrix.WebGpu.Graphics.Tests

    Context, errors, lifetimes    GraphicsContextTests.cs
    Buffers                       GpuBufferTests.cs
    Textures, mipmaps, depth      GpuTextureTests.cs, HeadlessRenderTargetTests.cs
    Samplers and bind groups      BindingTests.cs
    WGSL diagnostics              GpuShaderTests.cs
    Vertex layouts                VertexLayoutTests.cs
    Render and compute pipelines  PipelineTests.cs
    Sprite batch                  SpriteBatchTests.cs
    Lit meshes, instancing, depth MeshRendererTests.cs, MeshShapesTests.cs
    Cameras                       CameraTests.cs
    Window handles                NativeWindowSourceTests.cs
    Sharing with Skia (also
      multisampled frames)        SkiaSharingTests.cs
    Adapters, features, limits    GraphicsCapabilitiesTests.cs
    Engine diagnostics, logging   GraphicsDiagnosticsTests.cs
    Queries                       GpuQuerySetTests.cs
    GPU timing                    GpuTimerTests.cs
    Render bundles                RenderBundleBuilderTests.cs
    Indirect draws, immediates,
      blend constant, stencil     RenderPassTests.cs
    Indirect dispatch, dynamic
      offsets, push constants     ComputePassTests.cs
    Copies, clears, uploads,
      command buffers, waits      GraphicsFrameTests.cs
    Buffer mapping                GpuBufferTests.cs
    Texture regions, native
      images                      GpuTextureTests.cs
    SPIR-V, GLSL, trusted WGSL    GpuShaderTests.cs
    Adoption, wrapping handles    GraphicsContextTests.cs
    Regions, layouts, structs     TextureRegionTests.cs
    Decoding configuration        ImageUploadTests.cs
    Image files, GPU mipmaps,
      readback, saving, arrays    ImageTextureTests.cs
    Animated GIF / JPEG XL,
      frame lists                 AnimatedTextureTests.cs
    JPEG XL test files (in-test)  TestJxl.cs
    glTF models, instances,
      model renderer              ModelLoadingTests.cs
    Sparse animation keys         GltfModelLoaderTests.cs
    PBR shading, skinning,
      morph targets               ModelPbrTests.cs, ModelSkinningTests.cs,
                                  ModelMorphTests.cs
    Animation playback,
      blending, pose edits        AnimationPlayerTests.cs,
                                  AnimationSamplingTests.cs
    Animated models on the GPU    ModelAnimationRenderTests.cs
    Mirrored transforms           ModelMirroringTests.cs
    Frustum culling, NeverCull,
      grown bounds                FrustumCullingTests.cs, CullVolumeTests.cs,
                                  ModelBoundsTests.cs
    Point lights and spotlights   LocalLightRenderingTests.cs,
                                  LocalLightTests.cs
    Shadows: sun, cascades,
      spotlights, cut-outs, poses,
      frame kinds, SunShadowMap   ShadowRenderingTests.cs, ShadowsTests.cs,
                                  ModelShadowsTests.cs, SkiaSharingTests.cs
    Depth-only passes             RenderPassTests.cs
    Picking, labels, framing      PickingAndFramingTests.cs, RayTests.cs,
                                  CameraTests.cs
    Orbit controller              OrbitControllerTests.cs
    Instance looks, hidden nodes,
      EndOpaque / sky / EndBlended,
      two-pass glass, current-pose
      sort, texture transforms and
      overrides, frame statistics ModelRendererTests.cs,
                                  ModelInstanceTests.cs, ModelTests.cs
    Draw planning (runs, sort,
      two-pass, hidden, faded)    ModelDrawPlanTests.cs
    Level of detail, dither
      cross-fades, LOD shadows    LodRenderingTests.cs, LodInstanceTests.cs,
                                  LodDitherTests.cs
    Bloom                         BloomRendererTests.cs
    Glow layer                    GlowLayerTests.cs, GlowDrawingTests.cs
    GPU particles                 ParticleSystemTests.cs, ParticleMathTests.cs
    Frame timings                 FrameTimerTests.cs
    Wave field, CPU twin, rain,
      masks, stirring             WaveFieldTests.cs, WaveMathTests.cs,
                                  WaveMaskTests.cs
    Open-water waves              OpenWaterWavesTests.cs
    Fonts, shaping, measuring,
      outlines                    FontTests.cs
    Coverage rasterising          GlyphRasterizerTests.cs
    Glyph atlas, layout, packer   GlyphAtlasTests.cs, ShelfPackerTests.cs
    Paragraphs, fit to box        ParagraphTests.cs
    Text on the GPU (atlas text,
      text textures)              TextDrawingTests.cs, TextGalleryTests.cs
    Water surface, masks, flow,
      the frame order             WaterRenderingTests.cs, WaterSurfaceTests.cs,
                                  WaterCoverageTests.cs, WaterRendererTests.cs,
                                  WaterMathTests.cs, SceneCaptureTests.cs
    .hdr decoding                 RadianceHdrDecoderTests.cs
    Environments, BRDF LUT,
      procedural sky              EnvironmentMapTests.cs
    Image-based lighting, HDR
      path vs LDR path            ModelEnvironmentTests.cs
    Skybox                        SkyboxRendererTests.cs
    Tone mapping, preserve alpha,
      viewport insets             ToneMapperTests.cs
    Multisampling (MSAA)          MultisampledRenderingTests.cs,
                                  MultisamplingTests.cs
    Blend presets                 PresetsTests.cs
    Alpha modes, texture
      transforms (LitMaterial)    MeshRendererTests.cs

  https://github.com/ellisnet/CodeBrix.WebGpu/tree/main/samples/WebGpuModelViewer
    A complete application: LoadModel + ModelTextureCache, ModelInstance
    animation (Play / CrossFade / UpdateAll), the PBR ModelRenderer lit by a
    procedural sky and a sun, SkyboxRenderer, the HDR path with ToneMapper,
    a sprite-batch HUD with atlas text (fonts from the sample's files), a
    SkiaSharp overlay on the same GPU texture through Wrap(skiaDevice) +
    BeginFrame(skiaTarget), a live window from native handles, and headless
    PNG frames (also on Android: samples/WebGpuModelViewer.Android).

  https://github.com/ellisnet/CodeBrix.WebGpu/tree/main/samples/WebGpuGraphicsDemo
    One short scene per feature, live in a window or headless at a fixed
    time step: 1 vs 4 samples, model looks and the EndOpaque / sky /
    EndBlended order, frustum culling, picking with the OrbitController fed
    plain values, local lights, shadows (one map, cascades, spotlights),
    level of detail, glows and bloom, GPU particles, the FrameTimer, water
    (a stirred wave field, open water with a floating object, flow and
    masks), text (atlas HUD, labels that follow 3D points, paragraphs,
    fit-to-box, a text texture on a model) and three ways to put a
    CodeBrix.Imaging.Drawing animation over the 3D view: the frame read back
    as the drawing session's background, the Skia flavour drawing on the
    WebGpuSkiaTarget's canvas, and the animation uploaded as a texture.


QUICK REFERENCE CARD
====================

  using GraphicsContext gpu = GraphicsContext.Create();
  GpuBuffer vb = gpu.CreateVertexBuffer<MyVertex>(vertices);
  GpuTexture tex = gpu.CreateTextureFromRgba(w, h, rgba, mipmaps: true);
  GpuShader sh = gpu.CreateShader(wgsl);
  GpuRenderPipeline p = gpu.CreateRenderPipeline(sh)
      .WithVertexBuffer<MyVertex>().WithColorTarget(fmt, BlendPreset.AlphaBlend)
      .WithDepth(TextureFormat.Depth32Float).WithCulling(CullPreset.Back).Build();
  using GraphicsFrame f = gpu.BeginFrame();
  using (RenderPass pass = f.BeginRenderPass(target, Color4.Black)) { ... }
  f.Submit();
  SpriteBatch: Begin(pass) ... Draw / Fill* / Draw* ... End()
  MeshRenderer: Begin(pass, camera, lighting) ... Draw / DrawInstanced ... End()
  HeadlessRenderTarget: View, ReadRgba(), ReadDepth()
  WindowSurface: Configure, TryAcquire, Present, Resize
  MSAA: gpu.CreateHeadlessTargetWithSamples(w, h, 4) / target.SetSampleCount(4) /
          surface.SetSampleCount(4) / gpu.BeginMultisampledFrame(skiaTarget,
          color, depth); own pipelines WithSampleCount(pass.Target.SampleCount)
  Features: GraphicsContextOptions.RequiredFeatures / RequestAllAdapterFeatures
  Timing: CreateTimer -> Pass(slot) / Resolve(frame) / ReadMilliseconds();
          CreateFrameTimer -> BeginFrame / Pass("scene") / EndFrame(frame) ->
          Timings.ToString() (never blocks; "gpu n/a" without timestamps)
  Indirect: CreateIndirectBuffer<DrawIndirectArgs> -> pass.DrawIndirect(buffer)
  Bundles: CreateRenderBundle(target) ... Finish() -> pass.ExecuteBundle(bundle)
  Mapping: Map / MapAsync -> GetMappedSpan<T>() -> Unmap
  Immediates: WithImmediates<T>() -> pass.SetImmediates(in value)
  Images: CreateTextureFromFile(path[, TextureLoadOptions.Data]) -> ToImage /
          SaveAsPng / SaveAs(path)
  Animated: CreateAnimatedTexture("a.gif" or "a.jxl") -> batch.Draw(anim, elapsed, rect, tint)
  Models: LoadModel("m.glb") -> CreateInstance(world) ->
          CreateModelRenderer(): Begin / Draw(instance) / End  (PBR, GPU
          skinning + morphs; SetLocalTransform / SetMorphWeight /
          BeginPoseEdit to pose); with a sky: EndOpaque / sky.Draw /
          EndBlended; instance.Tint / Alpha / EmissiveStrength /
          SetNodeVisible; renderer.SortBlendedByCurrentPose and
          TwoPassDoubleSided = true to draw as the WebPlatform renderer;
          renderer.FrustumCulling = true (+ instance.NeverCull) culls as it
  Lights: lighting.LocalLights.Add(new PointLight(pos, color, i, range)) /
          new SpotLight(pos, dir, color, i, range, inner, outer)
  Shadows: lighting.SunShadows = SunShadowSettings.Covering(min, max)
          [.WithCascades(4, reach)]; spot.CastsShadows = true;
          instance.CastsShadows / ReceivesShadows; renderer.SunShadowMap
  LOD: new LodInstance(world, new[] { new LodLevel(near, 50f), new LodLevel(
          far, float.PositiveInfinity) }) -> models.DrawLod(lod) between
          Begin and EndOpaque; models.LodDistanceScale
  Bloom: gpu.CreateBloomRenderer().Apply(frame, hdr.Color) before tone mapping
  Glows: glows.Begin(pass, camera, time) / Add(new Glow(p, size, color, i)) /
          AddOriented(glow, GlowFacing.Flat(normal, aspect)) / End()
  Particles: gpu.CreateParticleSystem(options); Emitter / Settings;
          Update(frame, dt) outside passes; Draw / DrawLit(pass, camera[, lighting])
  Water: field = gpu.CreateWaveField(options); field.Drop / SetRain / SetMask /
          StirPress(id, surface.FieldPoint(ray)); field.Update(frame, dt)
          outside passes; pass A (models, EndOpaque, sky) ->
          water.CaptureScene(frame, hdr) -> pass B (hdr.View, null, null):
          water.Draw(pass, new WaterFrame(camera, lighting, t,
          models.SunShadowMap), new WaterSurface { Field = WaterField.Of(field),
          OpenWaves = OpenWaterWaves.FromWind(dir, wind, 8, seed), Mask =
          gpu.CreateWaterMask(WaterCoverage.Ellipse(128, 128, 3f)), Flow = v })
          then models.EndBlended(pass); sea.HeightAt / NormalAt float things
  Text: font = Font.FromBytes(bytes); atlas = new GlyphAtlas();
          quads = atlas.LayoutText(font, "Score 10", 24f) (or ParagraphQuads(
          font, font.LayoutParagraph(text, 18f, new ParagraphOptions { Width =
          300f }))); tex = atlas.CreateTexture(gpu) / atlas.UploadTo(tex);
          batch.DrawText(tex, quads, origin, Color4.White); a sign:
          gpu.CreateTextTexture(font, "Hi", 48f) -> .Texture / .Origin
  Depth-only pass: frame.BeginRenderPass(RenderTargetView.FromDepth(
          depthArray.CreateLayerView(i)), null, 1f)
  Picking: camera.ScreenToRay(x, y, w, h).NearestBoxHit(boxes);
          camera.WorldToScreenPoint(p, w, h) -> X, Y, InView (labels)
  Orbit: new OrbitController(); DragBy / Pan / Wheel / Pinch from your
          input; per frame Update(dt), SetViewport(camera, h), Apply(camera);
          FrameBox(min, max, camera, aspect)
  Environments: gpu.CreateEnvironment("x.hdr" or "x.jxl") -> lighting.Environment =
          env (default: gpu.DefaultEnvironment sky); EnvironmentRotation /
          EnvironmentIntensity; gpu.CreateSkyboxRenderer().Draw(pass, camera,
          lighting); HDR: RGBA16Float target -> gpu.CreateToneMapper().Apply(
          frame, hdr.Color, finalView)
  Animation: instance.Animation.Play("walk") / CrossFade("run", 0.25f) /
          Blend(clip, weight, layer: 1); per frame
          AnimationPlayer.UpdateAll(instances, dt) (or instance.Animation.Update(dt))


END OF AGENT-README
================================================================================
