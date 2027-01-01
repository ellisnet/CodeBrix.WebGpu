wgpu-native-tools/patches/
================================================================================
Numbered patches, applied by EVERY build script (and refresh-upstream.sh, which
fails loudly when one stops applying) to a SCRATCH COPY of wgpu-native/ and
wgpu-hal/ and naga/ - never to the vendored trees, which stay byte-identical to their
archives. Unified diffs relative to wgpu-native-tools/ with a/ b/ prefixes:
`patch -p1` (bash), `git apply -p1` (Windows), in name order. 0001 and 0002 make
the build possible; the others fix behaviour, one concern each: a file name says whether it
is wgpu-native's own source, wgpu-hal's or naga's (0015 changes the last two, 0036 naga and
one list in wgpu-native, 0043 wgpu-hal and wgpu-native; the reason those two crates have folders of their own, beside
vendor/). They
carry their upstream provenance in the text above the diff (both tools ignore
it). Every behaviour patch is fenced by a test in tests/CodeBrix.WebGpu.Native.Tests
that fails on the unpatched engine.

0001-wgpu-native-crate-type-rlib.patch
    wgpu-native/Cargo.toml: crate-type = ["cdylib", "staticlib"] -> ["rlib"].
    wgpu-native ships only a cdylib and a staticlib, so it cannot be a cargo
    dependency. As an rlib it is one: codebrix-wgpu (a cdylib) links it, and
    rustc exports every #[no_mangle] extern "C" function of the linked rlib
    from the cdylib - all 228 of webgpu.h + wgpu.h, which every gate proves
    with nm / dumpbin against specs/expected-exports.txt. The cdylib and
    staticlib outputs are dropped (not merely joined by "rlib") because, as a
    dependency built with fat LTO, they would be linked a second time for
    nothing.

0002-wgpu-native-codebrix-bridge-module.patch
    wgpu-native/src/lib.rs: appends
        #[path = "../../codebrix-wgpu/bridge/bridge.rs"]
        pub mod codebrix_bridge;
    WHY: wgpu-native's handle structs (WGPUDeviceImpl, WGPUTextureImpl, ...)
    keep their wgpu-core context and ids in PRIVATE fields, and their helper
    types (ErrorSinkRaw, TextureData, QueueId) are private. Rust privacy is
    per module, so no other crate - and no unmodified-source trick (#[path] or
    include! of lib.rs) - can read those fields or build new handles; the
    wgpuCodebrix* functions need both (a device's Vulkan objects, an adopted
    device or wrapped texture returned AS a WGPUDevice / WGPUTexture). The one
    line makes our bridge/bridge.rs a child module of wgpu-native's crate root:
    it exposes accessors and constructors only, and every wgpuCodebrix* export
    stays in codebrix-wgpu/src/codebrix.rs. The relative path works because
    every script lays the scratch copy out as <scratch>/wgpu-native +
    <scratch>/codebrix-wgpu.

0003-wgpu-native-error-filter-internal.patch
    wgpu-native/src/lib.rs: wgpuDevicePushErrorScope accepts
    WGPUErrorFilter_Internal (it panicked on it - a process abort). handle_error
    asks wgpu-core's own WebGpuError classification, level by level, for the
    core error types that can be Internal or OutOfMemory: an internal error
    (shader generation, backend pipeline linkage) is stored as Error::Internal
    and captured by an Internal scope or reported as WGPUErrorType_Internal to
    the uncaptured-error callback; a wrapped DeviceError::OutOfMemory is now an
    OutOfMemory error (it was reported as Validation: `#[error(transparent)]`
    hides the DeviceError from the source() walk). Device loss keeps the old
    rule (a bare DeviceError::Lost). wgpuDevicePopErrorScope on an empty stack
    reports WGPUPopErrorScopeStatus_Error instead of panicking. No upstream fix
    (trunk and open PR #630 still panic on the filter; #630 maps Internal onto
    Validation).

0004-wgpu-native-pipeline-layout-absent-slots.patch
    wgpu-native/src/conv.rs: a NULL entry of
    WGPUPipelineLayoutDescriptor.bindGroupLayouts stays None (an absent slot,
    WebGPU's GPUBindGroupLayout?) instead of being dereferenced (a panic).
    wgpu-core validates the rest and reports through the error path. No
    upstream fix.

0005-wgpu-native-zero-init-workgroup-memory.patch
    wgpu-native/src/lib.rs: the pipeline conversions pass
    zero_initialize_workgroup_memory: true (hard-coded false before), as WebGPU
    requires and Rust wgpu defaults to. No option: wgpu.h has no pipeline
    extras struct to carry one. No upstream fix (PR #630 adds an extras field
    that still defaults to false).

0006-wgpu-native-map-async-whole-map-size.patch
    wgpu-native/src/lib.rs: backport of upstream PR #602 (d84d8acde2, merged
    after v29.0.1.1): wgpuBufferMapAsync with size == WGPU_WHOLE_MAP_SIZE maps
    from the offset to the end. Drop it when the vendored release contains it.

0007-wgpu-native-nonfatal-poll.patch
    wgpu-native/src/lib.rs: a failed wgpuDevicePoll wait (wrong submission
    index, device error) returns false and reports through the device's error
    path instead of aborting; wgpuInstanceProcessEvents logs instead of
    aborting. The Rust signature uses WGPUBool as wgpu.h declares (it returned
    a one-byte bool; the upper bits of the C result were garbage). C API
    unchanged. No upstream fix.

0008-wgpu-native-surface-usage-flags.patch
    wgpu-native/src/conv.rs: to_native_texture_usage_flags (the usages of
    wgpuSurfaceGetCapabilities) maps COPY_DST to CopyDst (it said CopySrc) and
    no longer drops STORAGE_BINDING and TRANSIENT. Backport of that hunk of
    commit 9b52924948 in open PR #630, adapted to wgpu-types 29 names.

0009-wgpu-native-debugger-capture-wgpubool.patch
    wgpu-native/src/lib.rs: wgpuDeviceStartGraphicsDebuggerCapture returns
    WGPUBool as wgpu.h declares (it returned a one-byte bool, as
    wgpuDevicePoll did). No upstream fix.

0010-wgpu-hal-metal-precise-math.patch
    wgpu-hal/src/metal/mod.rs + device.rs - outside wgpu-native, which is why
    wgpu-hal/ has a folder of its own (UPSTREAM.txt; codebrix-wgpu/Cargo.toml
    [patch.crates-io]). Adds a process-wide switch,
    wgpu_hal::metal::CODEBRIX_PRECISE_MATH (off by default), that
    Device::load_shader reads when it compiles naga's MSL: on, the
    MTLCompileOptions get MTLMathModeSafe + precise math functions (macOS 15 /
    iOS 18+) or fastMathEnabled = NO (older systems). codebrix-wgpu's
    wgpuCodebrixSetMetalPreciseMath sets it. Off, nothing differs from the
    crates.io crate. Why: Metal's default fast math removes NaN checks,
    reassociates and approximates transcendentals (measured on an Intel UHD 630:
    `x != x` false for a NaN, an error-free sum's error term 0, sin/cos 80/29
    ulps off) - allowed by WGSL, so the default stays, but fatal for kernels
    that rely on IEEE behaviour (CodeBrix.Graphics3D.Cycles' WGSL device). FMA
    contraction is not switched off by either setting. Fenced by
    MetalPreciseMathTests (macOS) and the smoke test's Metal checks. No
    upstream option.

0011-wgpu-native-pipeline-cache-chain.patch
    wgpu-native/src/lib.rs: wgpuDeviceCreateComputePipeline and
    wgpuDeviceCreateRenderPipeline pass wgpu-core the pipeline cache of a chained
    WGPUCodebrixPipelineDescriptorExtras (codebrix_wgpu.h; sType
    WGPUSType_CodebrixPipelineDescriptorExtras = 0x000C0001) instead of the
    hard-coded `cache: None` behind upstream's `// TODO(wgpu.h)`. Two lines; the
    chain walk and the cache handle live in codebrix-wgpu/bridge/bridge.rs
    (pipeline_cache_of_chain, PipelineCacheImpl), the exports
    (wgpuCodebrixDeviceCreatePipelineCache, wgpuCodebrixPipelineCacheGetData /
    AddRef / Release, wgpuCodebrixAdapterGetPipelineCacheKey) in
    src/codebrix.rs. wgpu.h's C API is unchanged. Without it the Vulkan driver
    never sees a cache, so every first run recompiles every pipeline (worst on
    Android, where no driver disk cache hides it). Fenced by PipelineCacheTests
    (a_compute_ / a_render_pipeline_compiled_through_a_cache_fills_it: the
    cache's data stays at its empty size on the unpatched engine - verified
    2026-10-26) and the smoke test's "the chained cache grew" check. UPSTREAM:
    open draft PR gfx-rs/wgpu-native #618 (2026-07-11, unmerged) does the same
    with wgpu.h types (WGPUPipelineCache, WGPUPipelineDescriptorExtras, sType
    0x0003000C); the CodeBrix contract copies its shapes under CodeBrix names.
    When a vendored release contains it, drop this patch and move the binding to
    upstream's names.

0012-wgpu-hal-metal-queue-accessor.patch
    wgpu-hal/src/metal/mod.rs: a public Queue::raw_queue() returning the
    MTLCommandQueue the Metal backend submits on (borrowed), the mirror of
    Device::raw_device(). wgpu-hal 29 keeps the queue in a private field
    (QueueShared::raw) with no accessor; its pre-objc2 Metal backend had one
    (Queue::as_raw). 0013 is its only user. Re-check on every bump; drop it with
    0013 when upstream exposes the queue again.

0013-wgpu-native-metal-command-queue.patch
    wgpu-native/src/lib.rs: wgpuQueueGetNativeMetalCommandQueue returns that
    queue (wgpu-core's queue_as_hal + raw_queue, borrowed like
    wgpuDeviceGetNativeMetalDevice's MTLDevice) instead of logging a warning and
    returning NULL ("Return null until upstream adds one back"). Off Metal it is
    still NULL; wgpu.h is unchanged. WHY: SkiaSharp's Metal GRContext needs the
    device AND a command queue, so without it the CodeBrix.WebGpu.Skia owned route
    on macOS (Create + CreateGrContext -> ZeroCopy) could not work at all. With the
    WebGPU device's own queue, Skia and WebGPU submit on one MTLCommandQueue and
    Metal orders their work (SharesQueueWithSkia, no waits), as on Vulkan and
    Direct3D 12. Fenced by MetalCommandQueueTests (the queue is non-null and its
    -device is the device's MTLDevice; the unpatched engine returns NULL -
    verified 2026-10-27), the Skia tests that build a GRContext on a WebGPU device
    (they skipped with "returned null" before), the Graphics
    Native_device_info_matches_the_backend test and the smoke test's
    "MTLCommandQueue belongs to the device's MTLDevice" check. The proc-table note
    "UNSUPPORTED: always returns NULL" was removed with it (GetProcStatus:
    Implemented on Metal builds, NotAvailableOnBackend elsewhere).

0014-naga-spirv-float-not-equal.patch
    naga/src/back/spv/block.rs: WGSL's `!=` on floats becomes OpFUnordNotEqual
    instead of OpFOrdNotEqual, so that it is true when an operand is a NaN, as IEEE
    754 defines it and as naga's MSL, HLSL and GLSL output has it. Without it `x != x`,
    the usual NaN test, is false for a NaN on every Vulkan device. For numbers nothing
    changes. WGSL allows both (it lets an implementation assume there are no NaNs);
    kernels ported from C (CodeBrix.Graphics3D.Cycles) depend on it. Fenced by
    NanComparisonTests (Vulkan). No upstream fix: the same line is in gfx-rs/wgpu
    trunk on 2026-12-22.

0015-vulkan-intel-windows-preserve-nan.patch
    naga/src/back/spv/writer.rs + wgpu-hal/src/vulkan/adapter.rs: on Intel's
    proprietary Windows Vulkan driver every shader the engine writes declares the
    SignedZeroInfNanPreserve execution mode (32-bit floats, and 16-bit ones when it
    uses them). Without it that driver compiles as if NaNs did not exist: `x != x` is
    false and `x == x` true for a NaN, and 0/0 is 1, whatever 0014 writes (measured on
    an Intel UHD Graphics 770, driver 32.0.101.7095). Only that driver is asked, and
    only when it reports the mode; every other one gets the same SPIR-V, byte for
    byte. To add a driver: driver_needs_nan_preserve in adapter.rs. Fenced by
    NanComparisonTests (Vulkan; on Intel under Windows every case of it fails without
    the patch). No upstream fix: wgpu 29.0.3 never uses float controls.

0016 to 0031: an application must be able to survive every call. No exported function
ends the process merely by being called any more, nor on a wrong size, state, format or
configuration; what is left are arguments no valid program passes (AGENT-README, LIMITS).
None has an upstream fix in wgpu-native (trunk of 2026-12-04). The patches build on each
other in this order: they change neighbouring code.

0016-wgpu-native-default-handlers-log.patch
    wgpu-native/src/lib.rs: the default uncaptured-error and device-lost handlers log
    (wgpuSetLogCallback) instead of panicking, a device descriptor without a device-lost
    callback gets the default handler too, and releasing a lost device or a surface
    texture whose discard fails logs. The handler functions keep their names:
    codebrix-wgpu/bridge/bridge.rs compares with them (fault listeners run before a
    default handler). Fenced by DefaultFaultHandlerTests.

0017-wgpu-native-unknown-features.patch
    wgpu-native/src/lib.rs + conv.rs: a device request with a feature the engine does
    not know fails and names it (it was skipped). WGPUFeatureName_CoreFeaturesAndLimits
    is answered from wgpu's downlevel capabilities, for adapters, devices and requests.
    Fenced by DeviceFeatureTests.

0018-wgpu-native-query-set-destroy.patch
    wgpu-native/src/lib.rs: wgpuQuerySetDestroy no longer drops the id that the release
    drops again; the memory goes with the last release. Fenced by QuerySetTests.

0019-wgpu-native-unimplemented-functions.patch
    wgpu-native/src/unimplemented.rs: what the engine cannot do fails as webgpu.h says
    (wgpuInstanceWaitAny, wgpuDeviceGetLostFuture, external textures) or does nothing
    (the SetLabel functions); wgpuTextureGetTextureBindingViewDimension is Undefined, as
    on every core device. Fenced by UnsupportedFunctionTests.

0020-wgpu-native-queries.patch
    wgpu-native/src/lib.rs + unimplemented.rs: wgpuDeviceGetAdapterInfo, the instance
    features and the WGSL language features; wgpuCreateInstance returns NULL for timed
    waits or an instance feature it lacks. wgpuGetProcAddress moves to
    codebrix-wgpu/src/codebrix.rs. Fenced by EngineQueryTests. A bump that makes naga's
    list of WGSL language extensions grow fails to compile until the list here follows.

0021-wgpu-native-buffer-mapping.patch
    wgpu-native/src/lib.rs + unimplemented.rs: a refused mapped range is NULL / Error and
    a log message; wgpuBufferReadMappedRange, wgpuBufferWriteMappedRange and
    wgpuBufferGetMapState (the state is followed in the buffer handle, wgpu-core has no
    query for it). Fenced by BufferMappedRangeTests.

0022-wgpu-native-async-pipelines.patch
    wgpu-native/src/lib.rs + unimplemented.rs: the two asynchronous pipeline functions,
    over the code of the synchronous ones; they call back before they return, and a
    failure goes to the callback only. Fenced by PipelineAsyncTests.

0023-wgpu-native-compilation-info.patch
    wgpu-native/src/lib.rs + unimplemented.rs: wgpuShaderModuleGetCompilationInfo, from
    the errors kept at creation. A SPIR-V or GLSL module that failed to parse can now be
    used: the pipeline creation is a validation error (it ended the process). Fenced by
    ShaderCompilationInfoTests.

0024-wgpu-native-nonfatal-submit.patch
    wgpu-native/src/lib.rs: a failed wgpuQueueSubmit / wgpuQueueSubmitForIndex goes to the
    device's error path; a command buffer that was finished but never submitted is freed
    with its last reference (it leaked). Fenced by QueueSubmitTests.

0025-wgpu-native-device-loss-budget.patch
    wgpu-native/src/conv.rs: WGPUInstanceExtras.budgetForDeviceLoss is read
    (budgetForDeviceCreation was used in its place). Fenced by DefaultFaultHandlerTests
    (the lost device).

0026-wgpu-native-render-bundle-encoder.patch
    wgpu-native/src/lib.rs: a render bundle encoder keeps the bind groups, pipelines and
    buffers recorded into it until it is finished or released (wgpu-core looks them up at
    finish: releasing one before that ended the process), and wgpuRenderBundleEncoderFinish
    reports invalid commands through the device's error path. Fenced by RenderBundleTests.

0027-wgpu-native-device-lost-callback.patch
    wgpu-native/src/lib.rs: the device-lost callback runs exactly once per device, from
    wgpu-core's device_set_device_lost_closure: Destroyed for wgpuDeviceDestroy and for the
    last release (with a null device; the release now destroys the device, as webgpu.h says),
    Unknown for a real loss, CallbackCancelled when the instance is released first. It ran
    only for errors that are a bare DeviceError::Lost, and for each of them. The callback is
    made with nothing locked. After it the uncaptured-error callback does not run any more.
    codebrix-wgpu/bridge/bridge.rs hooks its handler for the fault listeners. Fenced by
    DeviceLossTests.

0028-wgpu-native-nonfatal-surfaces.patch
    wgpu-native/src/lib.rs + conv.rs: wgpuInstanceCreateSurface returns NULL,
    wgpuSurfaceConfigure reports a device error and leaves the surface unconfigured,
    wgpuSurfaceGetCurrentTexture answers with the Error status; a surface may be configured,
    unconfigured or released while its texture is held. Fenced by SurfaceFailureTests.

0029-wgpu-hal-vulkan-surfaces.patch
    wgpu-hal/src/vulkan/instance.rs + swapchain/native.rs: a surface the driver refuses to
    create is an error (on Android: the window is in use), and a surface configured with
    another device gives its old swapchain back to the old one. The first half is in
    gfx-rs/wgpu trunk; no test provokes it. The second is run by SurfaceFailureTests
    (a_surface_of_a_destroyed_device_...), which cannot tell a driver that tolerates the
    wrong device from a right one.

0030-wgpu-native-render-bundle-formats.patch
    wgpu-native/src/lib.rs: a render bundle encoder with impossible formats or sample counts
    is a device error and an encoder that can be used without harm. Fenced by
    RenderBundleTests.

0031-wgpu-native-zero-sizes.patch
    wgpu-native/src/lib.rs + conv.rs: sizes, counts and strides of 0, a missing
    depthWriteEnabled and the default view dimension of texture layouts no longer end the
    process. Fenced by ZeroSizeTests.

0032-wgpu-hal-vulkan-color-target-input-attachment.patch
    wgpu-hal/src/vulkan/device.rs: images of single-sampled colour targets also get the
    input-attachment usage, without which Skia's Graphite renderer cannot draw into the
    engine's textures. Not depth (measured: up to 55 % slower on an Intel GPU), not
    multisampled. ColorTargetTests draws to every kind of target; the usage itself shows only
    to Skia and to Vulkan's validation layer.

0033 to 0039: WGSL's subgroups as the standard has them (W3C Candidate Recommendation Draft of
2026-11-28). Fenced by SubgroupTests (GPU), naga-tests/ (the texts of every back end, the
errors) and two checks of the smoke test.

0033-naga-enable-subgroups.patch
    naga: `enable subgroups;` where the adapter has the operations, and filters of the
    diagnostic subgroup_uniformity, which never triggers here. The operations still work
    without the directive.

0034-naga-subgroup-elect.patch
    naga: subgroupElect(), in the validator and every back end.

0035-naga-subgroup-index-types.patch
    naga: an invocation id may be an i32 or an unsuffixed number, a delta or mask an
    unsuffixed number; constants and override expressions out of range are errors.

0036-naga-subgroup-ids.patch
    naga + a list in wgpu-native/src/lib.rs: subgroup_id and subgroup_invocation_id in
    workgroups of any shape. They were refused because naga's HLSL computed the subgroup id
    from the thread's index, which is right only when waves hold consecutive threads. HLSL now
    counts the waves. The WGSL language feature subgroup_id.

0037-naga-subgroup-bitwise-and-ballot.patch
    naga: subgroupAnd / Or / Xor of i32 in HLSL (its functions take unsigned integers only);
    ballots of 64 invocations in MSL. The second half is in gfx-rs/wgpu trunk.

0038-wgpu-hal-vulkan-subgroup-extended-types.patch
    wgpu-hal/src/vulkan/adapter.rs: Vulkan's shaderSubgroupExtendedTypes, without which
    subgroup operations on f16 and 64-bit integers are not allowed (the validation layer says
    so; drivers seen so far run them all the same).

0039-wgpu-native-subgroups-feature.patch
    wgpu-native/src/lib.rs + conv.rs: WGPUFeatureName_Subgroups beside
    WGPUNativeFeature_Subgroup. codebrix-wgpu/src/codebrix.rs has the same rule for adopted
    Vulkan devices (lacks_standard_subgroups).

0040-wgpu-native-dynamic-dxc.patch
    wgpu-native/src/conv.rs: WGPUDx12Compiler_Dxc without a path looks for dxcompiler.dll, as
    wgpu.h says. An undefined path ended the process; an empty one was taken for a file name, so
    there was no Direct3D 12 adapter. Direct3D 12 only. Fenced by ShaderCompilerPathTests.

0041-wgpu-native-abort-pending-maps.patch
    wgpu-native/src/lib.rs: a map still pending when its device is destroyed, released for
    the last time or lost calls back with Aborted, as webgpu.h says. It was reported as
    Success with a NULL range. Fenced by PendingMapTests.

0042-wgpu-native-late-bundle-finish.patch
    wgpu-native/src/lib.rs: wgpuRenderBundleEncoderFinish after the last release of the
    device is an error that is logged and gives an invalid bundle; it ended the process.
    The encoder shares the holder of wgpu-core's device id with the device. Fenced by
    RenderBundleTests.

0043-wgpu-hal-vulkan-handed-out-images.patch
    wgpu-hal/src/vulkan/ + wgpu-native/src/lib.rs: the VkImage and the memory of a texture
    that wgpuCodebrixTextureGetVulkanInfo gave to the application survive the loss of the
    device until the texture's last release or wgpuTextureDestroy. The poll after a loss
    freed them under the application's own GPU work. codebrix-wgpu/bridge/bridge.rs
    (hand_out_image) and src/codebrix.rs set it. Fenced by HandedOutImageTests.

0044-wgpu-hal-vulkan-wait-for-acquired-image.patch
    wgpu-hal/src/vulkan/swapchain/native.rs: once a surface has given an image, the wait until
    it is ready has no time limit. It had one of a second, and then the whole device was given
    up as lost. Fenced by SlowSurfaceImageTests.

0045-wgpu-native-android-memory-hint.patch
    wgpu-native/src/conv.rs: on Android the allocator starts with small memory blocks
    (MemoryHints::MemoryUsage). Measured on a tablet with an Adreno 730 (2026-12-31, "GL mtrack"
    of `dumpsys meminfo`): a device alone took about 197 MB and takes 13 MB with the patch; eight
    canvases drawn with Skia in every frame take 69 MB in place of 237, with the same frame
    times. A large 3D scene was not measured. Nothing changes elsewhere, so no test of the
    desktop can fence it: measure it this way again when the allocator changes.

0046-wgpu-hal-vulkan-frame-sharing-extensions.patch
    wgpu-hal/src/vulkan/adapter.rs: the engine's own Vulkan devices enable, where the driver has
    them, VK_KHR_external_semaphore_fd, VK_EXT_queue_family_foreign and, on Android,
    VK_ANDROID_external_memory_android_hardware_buffer, so that an application can take images
    from another Vulkan device and wait for it on the GPU. An adopted device does not need them.
    Fenced by FrameSharingExtensionTests; hardware buffers by android/frame-sharing-check.c,
    which is run by hand on a device (its header says how).

0047-wgpu-hal-vulkan-declared-image-state.patch
    wgpu-hal/src/vulkan/: the first barrier of a texture made with
    wgpuCodebrixDeviceCreateTextureFromVulkanImage starts from the state the application
    declared. It started from VK_IMAGE_LAYOUT_UNDEFINED, which allows the driver to drop what the
    image holds. codebrix-wgpu/src/codebrix.rs passes the state on. Fenced by
    WrappedImageStateTests, which looks at the barrier: most drivers keep the contents anyway.

Record a new patch in UPSTREAM.txt and BUILD-PROVENANCE.txt.
