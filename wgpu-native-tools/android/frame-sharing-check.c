/*
 * frame-sharing-check.c - takes frames from another Vulkan device into a WebGPU device, on an Android device
 *
 *   frame-sharing-check <path to libcodebrix_wgpu.so>
 *
 * The check of patches/0046 that no desktop can do: hardware buffers and sync files. A second VkInstance and VkDevice,
 * as another renderer in the process has them, fill an AHardwareBuffer with two colours that change with every frame.
 * The WebGPU device takes the buffer as a texture, a shader reads it, and both colours are read back. Each side waits for
 * the other on the GPU only, with a semaphore that travels as a sync file. Exit code 0: every frame was right.
 *
 * Not part of a build. Compile it with the NDK of linux/pins.env for ONE ABI, from wgpu-native-tools/:
 *   <ndk>/toolchains/llvm/prebuilt/linux-x86_64/bin/<triple>33-clang -std=c11 -O1 -Wall -Wextra \
 *       -Iwgpu-native/ffi -Iwgpu-native/ffi/webgpu-headers -Icodebrix-wgpu/include \
 *       -Wl,-z,max-page-size=16384 -o frame-sharing-check android/frame-sharing-check.c -ldl -lvulkan -landroid
 * push it beside the library of the SAME ABI to /data/local/tmp/<folder>, run it there, and remove the folder.
 */
#define VK_USE_PLATFORM_ANDROID_KHR
#include <android/hardware_buffer.h>
#include <dlfcn.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>
#include <unistd.h>
#include <vulkan/vulkan.h>
#include "webgpu.h"
#include "wgpu.h"
#include "codebrix_wgpu.h"

#define W 512u
#define H 256u
#define FRAMES 120
#define STRIDE (W * 4u) /* a multiple of 256 */
#define VK(call) do { VkResult r_ = (call); if (r_ != VK_SUCCESS) { printf("FAIL: %s = %d (line %d)\n", #call, r_, __LINE__); return 1; } } while (0)
#define REQUIRE(what) do { if (!(what)) { printf("FAIL: %s (line %d)\n", #what, __LINE__); return 1; } } while (0)

#define FUNCS(X) X(CreateInstance) X(InstanceRequestAdapter) X(AdapterRequestDevice) X(AdapterGetInfo) X(DeviceGetQueue) \
    X(CodebrixGetBuildInfo) X(CodebrixDeviceGetVulkanInfo) X(CodebrixDeviceCreateTextureFromVulkanImage) X(CodebrixDevicePoll) \
    X(DeviceCreateShaderModule) X(DeviceCreateRenderPipeline) X(RenderPipelineGetBindGroupLayout) X(DeviceCreateBindGroup) \
    X(DeviceCreateTexture) X(TextureCreateView) X(DeviceCreateBuffer) X(DeviceCreateCommandEncoder) X(CommandEncoderBeginRenderPass) \
    X(RenderPassEncoderSetPipeline) X(RenderPassEncoderSetBindGroup) X(RenderPassEncoderDraw) X(RenderPassEncoderEnd) \
    X(RenderPassEncoderRelease) X(CommandEncoderCopyTextureToBuffer) X(CommandEncoderFinish) X(CommandEncoderRelease) X(QueueSubmit) \
    X(CommandBufferRelease) X(BufferMapAsync) X(BufferGetConstMappedRange) X(BufferUnmap)
#define DECLARE(name) static WGPUProc##name p##name;
FUNCS(DECLARE)

static int g_errors;
static void on_error(WGPUDevice const *device, WGPUErrorType type, WGPUStringView message, void *u1, void *u2) {
    (void)device; (void)u1; (void)u2;
    g_errors++;
    printf("WebGPU error %d: %.*s\n", (int)type, (int)message.length, message.data);
}
static void on_adapter(WGPURequestAdapterStatus s, WGPUAdapter a, WGPUStringView m, void *u1, void *u2) { (void)s; (void)m; (void)u2; *(WGPUAdapter *)u1 = a; }
static void on_device(WGPURequestDeviceStatus s, WGPUDevice d, WGPUStringView m, void *u1, void *u2) { (void)s; (void)m; (void)u2; *(WGPUDevice *)u1 = d; }
static void on_map(WGPUMapAsyncStatus s, WGPUStringView m, void *u1, void *u2) { (void)m; (void)u2; *(int *)u1 = s == WGPUMapAsyncStatus_Success ? 1 : -1; }

/* One side: a VkDevice, its queue, and its view of the hardware buffer. */
typedef struct Side {
    VkPhysicalDevice physical;
    VkDevice device;
    VkQueue queue;
    uint32_t family;
    VkCommandPool pool;
    VkCommandBuffer commands[2];
    VkFence fences[2];
    VkImage image;
    VkDeviceMemory memory;
    PFN_vkGetAndroidHardwareBufferPropertiesANDROID buffer_properties;
    PFN_vkGetSemaphoreFdKHR get_file;
    PFN_vkImportSemaphoreFdKHR import_file;
} Side;

static uint32_t memory_type(VkPhysicalDevice physical, uint32_t bits, VkMemoryPropertyFlags wanted) {
    VkPhysicalDeviceMemoryProperties m;
    vkGetPhysicalDeviceMemoryProperties(physical, &m);
    for (uint32_t i = 0; i < m.memoryTypeCount; i++)
        if ((bits >> i & 1u) && (m.memoryTypes[i].propertyFlags & wanted) == wanted) return i;
    return UINT32_MAX;
}

static int open_side(Side *s, AHardwareBuffer *buffer) {
    s->buffer_properties = (PFN_vkGetAndroidHardwareBufferPropertiesANDROID)vkGetDeviceProcAddr(s->device, "vkGetAndroidHardwareBufferPropertiesANDROID");
    s->get_file = (PFN_vkGetSemaphoreFdKHR)vkGetDeviceProcAddr(s->device, "vkGetSemaphoreFdKHR");
    s->import_file = (PFN_vkImportSemaphoreFdKHR)vkGetDeviceProcAddr(s->device, "vkImportSemaphoreFdKHR");
    REQUIRE(s->buffer_properties && s->get_file && s->import_file);
    VkCommandPoolCreateInfo pool = { .sType = VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO, .flags = VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT, .queueFamilyIndex = s->family };
    VK(vkCreateCommandPool(s->device, &pool, NULL, &s->pool));
    VkCommandBufferAllocateInfo allocate = { .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO, .commandPool = s->pool, .commandBufferCount = 2 };
    VK(vkAllocateCommandBuffers(s->device, &allocate, s->commands));
    VkFenceCreateInfo fence = { .sType = VK_STRUCTURE_TYPE_FENCE_CREATE_INFO, .flags = VK_FENCE_CREATE_SIGNALED_BIT };
    for (int i = 0; i < 2; i++) VK(vkCreateFence(s->device, &fence, NULL, &s->fences[i]));

    VkAndroidHardwareBufferPropertiesANDROID properties = { .sType = VK_STRUCTURE_TYPE_ANDROID_HARDWARE_BUFFER_PROPERTIES_ANDROID };
    VK(s->buffer_properties(s->device, buffer, &properties));
    VkExternalMemoryImageCreateInfo external = { .sType = VK_STRUCTURE_TYPE_EXTERNAL_MEMORY_IMAGE_CREATE_INFO, .handleTypes = VK_EXTERNAL_MEMORY_HANDLE_TYPE_ANDROID_HARDWARE_BUFFER_BIT_ANDROID };
    VkImageCreateInfo image = { .sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO, .pNext = &external, .imageType = VK_IMAGE_TYPE_2D, .format = VK_FORMAT_R8G8B8A8_UNORM,
        .extent = { W, H, 1 }, .mipLevels = 1, .arrayLayers = 1, .samples = VK_SAMPLE_COUNT_1_BIT, .tiling = VK_IMAGE_TILING_OPTIMAL,
        .usage = VK_IMAGE_USAGE_SAMPLED_BIT | VK_IMAGE_USAGE_TRANSFER_DST_BIT | VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT };
    VK(vkCreateImage(s->device, &image, NULL, &s->image));
    VkMemoryDedicatedAllocateInfo dedicated = { .sType = VK_STRUCTURE_TYPE_MEMORY_DEDICATED_ALLOCATE_INFO, .image = s->image };
    VkImportAndroidHardwareBufferInfoANDROID import = { .sType = VK_STRUCTURE_TYPE_IMPORT_ANDROID_HARDWARE_BUFFER_INFO_ANDROID, .pNext = &dedicated, .buffer = buffer };
    VkMemoryAllocateInfo memory = { .sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO, .pNext = &import, .allocationSize = properties.allocationSize,
        .memoryTypeIndex = memory_type(s->physical, properties.memoryTypeBits, 0) };
    VK(vkAllocateMemory(s->device, &memory, NULL, &s->memory));
    VK(vkBindImageMemory(s->device, s->image, s->memory, 0));
    return 0;
}

static void barrier(VkCommandBuffer commands, VkImage image, VkImageLayout from, VkImageLayout to, uint32_t source, uint32_t target,
                    VkPipelineStageFlags before, VkAccessFlags written, VkPipelineStageFlags after, VkAccessFlags read) {
    VkImageMemoryBarrier b = { .sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER, .srcAccessMask = written, .dstAccessMask = read, .oldLayout = from, .newLayout = to,
        .srcQueueFamilyIndex = source, .dstQueueFamilyIndex = target, .image = image, .subresourceRange = { VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1 } };
    vkCmdPipelineBarrier(commands, before, after, 0, 0, NULL, 0, NULL, 1, &b);
}

static int begin(Side *s, int which) {
    VK(vkWaitForFences(s->device, 1, &s->fences[which], VK_TRUE, 5000000000ull));
    VK(vkResetFences(s->device, 1, &s->fences[which]));
    VkCommandBufferBeginInfo info = { .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO, .flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT };
    VK(vkBeginCommandBuffer(s->commands[which], &info));
    return 0;
}

/* Submits; waits for *file first (taken over, -1 = nothing to wait for), and with `give` leaves a new sync file in it. */
static int submit(Side *s, int which, int *file, int give) {
    static VkSemaphore waited[2][2], given[2][2];
    static VkDevice devices[2];
    int side = devices[0] == s->device || devices[0] == VK_NULL_HANDLE ? 0 : 1;
    devices[side] = s->device;
    VK(vkEndCommandBuffer(s->commands[which]));
    /* the fence of this slot was waited for in begin(): its semaphores are free */
    if (waited[side][which]) { vkDestroySemaphore(s->device, waited[side][which], NULL); waited[side][which] = VK_NULL_HANDLE; }
    if (given[side][which]) { vkDestroySemaphore(s->device, given[side][which], NULL); given[side][which] = VK_NULL_HANDLE; }
    VkPipelineStageFlags stage = VK_PIPELINE_STAGE_ALL_COMMANDS_BIT;
    VkSubmitInfo info = { .sType = VK_STRUCTURE_TYPE_SUBMIT_INFO, .commandBufferCount = 1, .pCommandBuffers = &s->commands[which], .pWaitDstStageMask = &stage };
    if (*file >= 0) {
        VkSemaphoreCreateInfo create = { .sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO };
        VK(vkCreateSemaphore(s->device, &create, NULL, &waited[side][which]));
        VkImportSemaphoreFdInfoKHR import = { .sType = VK_STRUCTURE_TYPE_IMPORT_SEMAPHORE_FD_INFO_KHR, .semaphore = waited[side][which],
            .flags = VK_SEMAPHORE_IMPORT_TEMPORARY_BIT, .handleType = VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_SYNC_FD_BIT, .fd = *file };
        VK(s->import_file(s->device, &import));
        *file = -1;
        info.waitSemaphoreCount = 1;
        info.pWaitSemaphores = &waited[side][which];
    }
    if (give) {
        VkExportSemaphoreCreateInfo export = { .sType = VK_STRUCTURE_TYPE_EXPORT_SEMAPHORE_CREATE_INFO, .handleTypes = VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_SYNC_FD_BIT };
        VkSemaphoreCreateInfo create = { .sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO, .pNext = &export };
        VK(vkCreateSemaphore(s->device, &create, NULL, &given[side][which]));
        info.signalSemaphoreCount = 1;
        info.pSignalSemaphores = &given[side][which];
    }
    VK(vkQueueSubmit(s->queue, 1, &info, s->fences[which]));
    if (give) {
        VkSemaphoreGetFdInfoKHR get = { .sType = VK_STRUCTURE_TYPE_SEMAPHORE_GET_FD_INFO_KHR, .semaphore = given[side][which], .handleType = VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_SYNC_FD_BIT };
        VK(s->get_file(s->device, &get, file)); /* -1 is allowed: signaled already */
    }
    return 0;
}

static WGPUStringView text(const char *t) { return (WGPUStringView){ t, strlen(t) }; }

int main(int argc, char **argv) {
    setvbuf(stdout, NULL, _IONBF, 0);
    REQUIRE(argc == 2);
    void *library = dlopen(argv[1], RTLD_NOW | RTLD_LOCAL);
    if (!library) { printf("FAIL: %s\n", dlerror()); return 1; }
#define RESOLVE(name) p##name = (WGPUProc##name)dlsym(library, "wgpu" #name); REQUIRE(p##name);
    FUNCS(RESOLVE)
    WGPUCodebrixBuildInfo build;
    memset(&build, 0, sizeof build);
    pCodebrixGetBuildInfo(&build);
    size_t last = build.patches.length;
    while (last > 0 && build.patches.data[last - 1] != ',') last--;
    printf("library: %.*s, last patch %.*s\n", (int)build.targetTriple.length, build.targetTriple.data,
           (int)(build.patches.length - last), build.patches.data + last);

    /* ---- the WebGPU device ---- */
    WGPUInstanceExtras extras = { .chain = { .sType = (WGPUSType)WGPUSType_InstanceExtras }, .backends = WGPUInstanceBackend_Vulkan };
    WGPUInstanceDescriptor instance_descriptor = { .nextInChain = &extras.chain };
    WGPUInstance instance = pCreateInstance(&instance_descriptor);
    WGPUAdapter adapter = NULL;
    WGPUDevice device = NULL;
    WGPURequestAdapterCallbackInfo adapter_callback = { .mode = WGPUCallbackMode_AllowSpontaneous, .callback = on_adapter, .userdata1 = &adapter };
    pInstanceRequestAdapter(instance, NULL, adapter_callback);
    REQUIRE(adapter);
    WGPUDeviceDescriptor device_descriptor = WGPU_DEVICE_DESCRIPTOR_INIT;
    device_descriptor.uncapturedErrorCallbackInfo.callback = on_error;
    WGPURequestDeviceCallbackInfo device_callback = { .mode = WGPUCallbackMode_AllowSpontaneous, .callback = on_device, .userdata1 = &device };
    pAdapterRequestDevice(adapter, &device_descriptor, device_callback);
    REQUIRE(device);
    WGPUQueue queue = pDeviceGetQueue(device);
    WGPUCodebrixVulkanDeviceInfo vulkan;
    memset(&vulkan, 0, sizeof vulkan);
    REQUIRE(pCodebrixDeviceGetVulkanInfo(device, &vulkan) == WGPUStatus_Success);
    static const char *const wanted[] = { "VK_KHR_external_memory_fd", "VK_KHR_external_semaphore_fd", "VK_EXT_queue_family_foreign", "VK_ANDROID_external_memory_android_hardware_buffer" };
    for (size_t w = 0; w < 4; w++) {
        int found = 0;
        for (size_t i = 0; i < vulkan.enabledDeviceExtensionCount; i++) {
            WGPUStringView name = vulkan.enabledDeviceExtensions[i].name;
            found |= name.length == strlen(wanted[w]) && memcmp(name.data, wanted[w], name.length) == 0;
        }
        printf("  %-52s %s\n", wanted[w], found ? "enabled" : "NOT ENABLED");
        REQUIRE(found);
    }

    /* ---- the other renderer: a VkInstance and VkDevice of its own on the same GPU ---- */
    VkPhysicalDeviceIDProperties id = { .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_ID_PROPERTIES };
    VkPhysicalDeviceProperties2 properties = { .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2, .pNext = &id };
    vkGetPhysicalDeviceProperties2((VkPhysicalDevice)vulkan.physicalDevice, &properties);
    printf("GPU: %s\n", properties.properties.deviceName);
    VkApplicationInfo application = { .sType = VK_STRUCTURE_TYPE_APPLICATION_INFO, .apiVersion = VK_API_VERSION_1_1 };
    VkInstanceCreateInfo create_instance = { .sType = VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO, .pApplicationInfo = &application };
    VkInstance other_instance;
    VK(vkCreateInstance(&create_instance, NULL, &other_instance));
    VkPhysicalDevice physical[8];
    uint32_t count = 8;
    vkEnumeratePhysicalDevices(other_instance, &count, physical);
    Side other = { 0 }, own = { 0 };
    for (uint32_t i = 0; i < count; i++) {
        VkPhysicalDeviceIDProperties candidate = { .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_ID_PROPERTIES };
        VkPhysicalDeviceProperties2 p = { .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2, .pNext = &candidate };
        vkGetPhysicalDeviceProperties2(physical[i], &p);
        if (memcmp(candidate.deviceUUID, id.deviceUUID, VK_UUID_SIZE) == 0) other.physical = physical[i];
    }
    REQUIRE(other.physical);
    float priority = 1.0f;
    VkDeviceQueueCreateInfo create_queue = { .sType = VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO, .queueCount = 1, .pQueuePriorities = &priority };
    VkDeviceCreateInfo create_device = { .sType = VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO, .queueCreateInfoCount = 1, .pQueueCreateInfos = &create_queue, .enabledExtensionCount = 3, .ppEnabledExtensionNames = wanted + 1 };
    VK(vkCreateDevice(other.physical, &create_device, NULL, &other.device));
    vkGetDeviceQueue(other.device, 0, 0, &other.queue);
    own.physical = (VkPhysicalDevice)vulkan.physicalDevice;
    own.device = (VkDevice)vulkan.device;
    own.queue = (VkQueue)vulkan.queue;
    own.family = vulkan.queueFamilyIndex;

    AHardwareBuffer_Desc description = { .width = W, .height = H, .layers = 1, .format = AHARDWAREBUFFER_FORMAT_R8G8B8A8_UNORM,
        .usage = AHARDWAREBUFFER_USAGE_GPU_SAMPLED_IMAGE | AHARDWAREBUFFER_USAGE_GPU_COLOR_OUTPUT };
    AHardwareBuffer *buffer = NULL;
    REQUIRE(AHardwareBuffer_allocate(&description, &buffer) == 0);
    if (open_side(&other, buffer) || open_side(&own, buffer)) return 1;

    /* two staging buffers with the picture of a frame */
    VkBuffer staging[2];
    uint32_t *pixels[2];
    for (int i = 0; i < 2; i++) {
        VkBufferCreateInfo create = { .sType = VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO, .size = W * H * 4, .usage = VK_BUFFER_USAGE_TRANSFER_SRC_BIT };
        VK(vkCreateBuffer(other.device, &create, NULL, &staging[i]));
        VkMemoryRequirements needs;
        vkGetBufferMemoryRequirements(other.device, staging[i], &needs);
        VkMemoryAllocateInfo allocate = { .sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO, .allocationSize = needs.size,
            .memoryTypeIndex = memory_type(other.physical, needs.memoryTypeBits, VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT | VK_MEMORY_PROPERTY_HOST_COHERENT_BIT) };
        VkDeviceMemory memory;
        VK(vkAllocateMemory(other.device, &allocate, NULL, &memory));
        VK(vkBindBufferMemory(other.device, staging[i], memory, 0));
        VK(vkMapMemory(other.device, memory, 0, VK_WHOLE_SIZE, 0, (void **)&pixels[i]));
    }

    /* ---- what WebGPU does with a frame: a shader reads the texture into a target of its own ---- */
    WGPUTextureDescriptor texture_descriptor = WGPU_TEXTURE_DESCRIPTOR_INIT;
    texture_descriptor.usage = WGPUTextureUsage_TextureBinding;
    texture_descriptor.size = (WGPUExtent3D){ W, H, 1 };
    texture_descriptor.format = WGPUTextureFormat_RGBA8Unorm;
    WGPUTexture shared = pCodebrixDeviceCreateTextureFromVulkanImage(device, (void *)own.image, &texture_descriptor, WGPUCodebrixTextureState_ShaderResource);
    REQUIRE(shared);
    texture_descriptor.usage = WGPUTextureUsage_RenderAttachment | WGPUTextureUsage_CopySrc;
    WGPUTexture target = pDeviceCreateTexture(device, &texture_descriptor);
    WGPUTextureView shared_view = pTextureCreateView(shared, NULL), target_view = pTextureCreateView(target, NULL);
    WGPUShaderSourceWGSL wgsl = { .chain = { .sType = WGPUSType_ShaderSourceWGSL }, .code = text(
        "@group(0) @binding(0) var frame: texture_2d<f32>;\n"
        "@vertex fn vs(@builtin(vertex_index) i: u32) -> @builtin(position) vec4f { return vec4f(f32(i & 1u) * 4.0 - 1.0, f32(i >> 1u) * 4.0 - 1.0, 0.0, 1.0); }\n"
        "@fragment fn fs(@builtin(position) p: vec4f) -> @location(0) vec4f { return textureLoad(frame, vec2i(p.xy), 0); }\n") };
    WGPUShaderModuleDescriptor module_descriptor = { .nextInChain = &wgsl.chain };
    WGPUShaderModule module = pDeviceCreateShaderModule(device, &module_descriptor);
    WGPUColorTargetState color = WGPU_COLOR_TARGET_STATE_INIT;
    color.format = WGPUTextureFormat_RGBA8Unorm;
    WGPUFragmentState fragment = WGPU_FRAGMENT_STATE_INIT;
    fragment.module = module; fragment.entryPoint = text("fs"); fragment.targetCount = 1; fragment.targets = &color;
    WGPURenderPipelineDescriptor pipeline_descriptor = WGPU_RENDER_PIPELINE_DESCRIPTOR_INIT;
    pipeline_descriptor.vertex.module = module; pipeline_descriptor.vertex.entryPoint = text("vs"); pipeline_descriptor.fragment = &fragment;
    WGPURenderPipeline pipeline = pDeviceCreateRenderPipeline(device, &pipeline_descriptor);
    WGPUBindGroupEntry entry = WGPU_BIND_GROUP_ENTRY_INIT;
    entry.textureView = shared_view;
    WGPUBindGroupDescriptor group_descriptor = WGPU_BIND_GROUP_DESCRIPTOR_INIT;
    group_descriptor.layout = pRenderPipelineGetBindGroupLayout(pipeline, 0); group_descriptor.entryCount = 1; group_descriptor.entries = &entry;
    WGPUBindGroup group = pDeviceCreateBindGroup(device, &group_descriptor);
    WGPUBufferDescriptor readback_descriptor = WGPU_BUFFER_DESCRIPTOR_INIT;
    readback_descriptor.usage = WGPUBufferUsage_MapRead | WGPUBufferUsage_CopyDst; readback_descriptor.size = STRIDE * H;
    WGPUBuffer readback = pDeviceCreateBuffer(device, &readback_descriptor);
    REQUIRE(pipeline && group && readback && g_errors == 0);

    /* ---- the frames ---- */
    int wrong = 0, files = 0, file = -1;
    for (int f = 0; f < FRAMES; f++) {
        int slot = f & 1;
        uint32_t left = 0xFF000000u | ((uint32_t)(f * 37) & 0xFFu), right = 0xFF000000u | (((uint32_t)(f * 91) & 0xFFu) << 16) | 0x4000u;
        /* the other renderer draws: the buffer comes back from WebGPU in GENERAL, and is given away in GENERAL */
        if (begin(&other, slot)) return 1;
        for (uint32_t i = 0; i < W * H; i++) pixels[slot][i] = i % W < W / 2 ? left : right;
        barrier(other.commands[slot], other.image, f ? VK_IMAGE_LAYOUT_GENERAL : VK_IMAGE_LAYOUT_UNDEFINED, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL,
                f ? VK_QUEUE_FAMILY_FOREIGN_EXT : VK_QUEUE_FAMILY_IGNORED, f ? other.family : VK_QUEUE_FAMILY_IGNORED,
                VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, 0, VK_PIPELINE_STAGE_TRANSFER_BIT, VK_ACCESS_TRANSFER_WRITE_BIT);
        VkBufferImageCopy copy = { .imageSubresource = { VK_IMAGE_ASPECT_COLOR_BIT, 0, 0, 1 }, .imageExtent = { W, H, 1 } };
        vkCmdCopyBufferToImage(other.commands[slot], staging[slot], other.image, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &copy);
        barrier(other.commands[slot], other.image, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, VK_IMAGE_LAYOUT_GENERAL, other.family, VK_QUEUE_FAMILY_FOREIGN_EXT,
                VK_PIPELINE_STAGE_TRANSFER_BIT, VK_ACCESS_TRANSFER_WRITE_BIT, VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, 0);
        if (submit(&other, slot, &file, 1)) return 1;
        files += file >= 0;

        /* WebGPU's device takes it, waiting on the GPU */
        if (begin(&own, 0)) return 1;
        barrier(own.commands[0], own.image, VK_IMAGE_LAYOUT_GENERAL, VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL, VK_QUEUE_FAMILY_FOREIGN_EXT, own.family,
                VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, 0, VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, VK_ACCESS_SHADER_READ_BIT);
        if (submit(&own, 0, &file, 0)) return 1;
        WGPUCommandEncoder encoder = pDeviceCreateCommandEncoder(device, NULL);
        WGPURenderPassColorAttachment attachment = WGPU_RENDER_PASS_COLOR_ATTACHMENT_INIT;
        attachment.view = target_view; attachment.loadOp = WGPULoadOp_Clear; attachment.storeOp = WGPUStoreOp_Store;
        WGPURenderPassDescriptor pass_descriptor = WGPU_RENDER_PASS_DESCRIPTOR_INIT;
        pass_descriptor.colorAttachmentCount = 1; pass_descriptor.colorAttachments = &attachment;
        WGPURenderPassEncoder pass = pCommandEncoderBeginRenderPass(encoder, &pass_descriptor);
        pRenderPassEncoderSetPipeline(pass, pipeline);
        pRenderPassEncoderSetBindGroup(pass, 0, group, 0, NULL);
        pRenderPassEncoderDraw(pass, 3, 1, 0, 0);
        pRenderPassEncoderEnd(pass);
        pRenderPassEncoderRelease(pass);
        WGPUTexelCopyTextureInfo from = WGPU_TEXEL_COPY_TEXTURE_INFO_INIT;
        from.texture = target;
        WGPUTexelCopyBufferInfo to = WGPU_TEXEL_COPY_BUFFER_INFO_INIT;
        to.buffer = readback; to.layout.bytesPerRow = STRIDE; to.layout.rowsPerImage = H;
        WGPUExtent3D size = { W, H, 1 };
        pCommandEncoderCopyTextureToBuffer(encoder, &from, &to, &size);
        WGPUCommandBuffer commands = pCommandEncoderFinish(encoder, NULL);
        pQueueSubmit(queue, 1, &commands);
        pCommandBufferRelease(commands);
        pCommandEncoderRelease(encoder);

        /* and gives it back */
        if (begin(&own, 1)) return 1;
        barrier(own.commands[1], own.image, VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL, VK_IMAGE_LAYOUT_GENERAL, own.family, VK_QUEUE_FAMILY_FOREIGN_EXT,
                VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, VK_ACCESS_SHADER_READ_BIT, VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, 0);
        if (submit(&own, 1, &file, 1)) return 1;
        files += file >= 0;

        int mapped = 0;
        WGPUBufferMapCallbackInfo map = { .mode = WGPUCallbackMode_AllowSpontaneous, .callback = on_map, .userdata1 = &mapped };
        pBufferMapAsync(readback, WGPUMapMode_Read, 0, STRIDE * H, map);
        WGPUCodebrixPollResult polled;
        pCodebrixDevicePoll(device, 1, 5000000000ull, NULL, &polled);
        REQUIRE(mapped == 1);
        const uint32_t *seen = pBufferGetConstMappedRange(readback, 0, STRIDE * H);
        int bad = 0;
        for (uint32_t i = 0; i < W * H; i++) bad += seen[i] != (i % W < W / 2 ? left : right);
        if (bad) { wrong++; printf("frame %d: %d wrong pixels, first %08X, want %08X\n", f, bad, seen[0], left); }
        pBufferUnmap(readback);
    }
    vkDeviceWaitIdle(other.device);
    /* does the process hold code of another ABI? (the x64 device translates arm64 libraries) */
    FILE *maps = fopen("/proc/self/maps", "r");
    char line[1024];
    int translated = 0;
    while (maps && fgets(line, sizeof line, maps)) translated |= strstr(line, "ndk_translation") || strstr(line, "/arm64/") || strstr(line, "houdini");
    printf("translated code in the process: %s\n", translated ? "YES" : "none");
    printf("%d frames, %d wrong, %d of %d hand-overs by sync file, %d WebGPU errors\n", FRAMES, wrong, files, FRAMES * 2, g_errors);
    printf(wrong == 0 && g_errors == 0 && !translated ? "PASSED\n" : "FAILED\n");
    return wrong == 0 && g_errors == 0 && !translated ? 0 : 1;
}
