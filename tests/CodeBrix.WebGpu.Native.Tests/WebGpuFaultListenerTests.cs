using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// <see cref="WebGpuFaultListener" /> (wgpuCodebrixDeviceAddFaultListener / RemoveFaultListener): fan-out after the
/// device's own uncaptured-error callback, never instead of it. Each test owns its device (errors are provoked).
/// </summary>
public unsafe class WebGpuFaultListenerTests
{
    // Set in the child process of a_listener_can_be_disposed_after_or_during_the_last_release_of_its_device.
    private const string ChildVariable = "CODEBRIX_FAULT_LISTENER_CHILD";

    private static void ProvokeValidationError(Device device)
    {
        BufferDescriptor descriptor = new BufferDescriptor { Usage = BufferUsage.MapRead | BufferUsage.MapWrite, Size = 16 };
        Buffer buffer = WebGpu.DeviceCreateBuffer(device, &descriptor);
        if (!buffer.IsNull) WebGpu.BufferRelease(buffer);
    }

    private static GpuSession Session()
    {
        GpuSession session = GpuSession.CreateForThisPlatform();
        if (session.SkipReason != null)
        {
            string reason = session.SkipReason;
            session.Dispose();
            Assert.Skip(reason);
        }

        return session;
    }

    [Fact]
    public void an_uncaptured_error_reaches_the_host_callback_first_then_the_listener()
    {
        //Arrange
        using GpuSession session = Session();
        using WebGpuFaultListener listener = WebGpuFaultListener.Attach(session.Device);
        List<(ErrorType Type, string Message, int HostCountThen)> seen = new List<(ErrorType, string, int)>();
        listener.UncapturedError += (type, message) => seen.Add((type, message, session.UncapturedErrors.Count));

        //Act
        ProvokeValidationError(session.Device);

        //Assert
        listener.Id.Should().NotBe(0UL);
        session.UncapturedErrors.Should().ContainSingle();
        seen.Should().ContainSingle();
        seen[0].Type.Should().Be(ErrorType.Validation);
        seen[0].Message.Should().NotBeNullOrEmpty();
        seen[0].HostCountThen.Should().Be(1, "the host's own callback ran before the listener");
    }

    [Fact]
    public void two_listeners_both_hear_and_a_disposed_one_never_again()
    {
        //Arrange
        using GpuSession session = Session();
        WebGpuFaultListener first = WebGpuFaultListener.Attach(session.Device);
        using WebGpuFaultListener second = WebGpuFaultListener.Attach(session.Device);
        int firstCount = 0;
        int secondCount = 0;
        first.UncapturedError += (_, _) => firstCount++;
        second.UncapturedError += (_, _) => secondCount++;

        //Act
        ProvokeValidationError(session.Device);
        first.Dispose();
        ProvokeValidationError(session.Device);

        //Assert
        firstCount.Should().Be(1);
        secondCount.Should().Be(2);
        session.UncapturedErrors.Count.Should().Be(2, "the host callback keeps running for every error");
        first.Id.Should().Be(0UL);
        first.Dispose();
    }

    [Fact]
    public void a_listener_cannot_be_disposed_from_inside_its_handler()
    {
        //Arrange
        using GpuSession session = Session();
        using WebGpuFaultListener listener = WebGpuFaultListener.Attach(session.Device);
        Exception thrown = null;
        listener.UncapturedError += (_, _) =>
        {
            try
            {
                listener.Dispose();
            }
            catch (WgpuException exception)
            {
                thrown = exception;
            }
        };

        //Act
        ProvokeValidationError(session.Device);

        //Assert
        thrown.Should().NotBeNull();
        listener.Id.Should().NotBe(0UL);
    }

    [Fact]
    public void a_listener_disposed_after_the_loss_stays_silent_and_the_errors_are_logged()
    {
        //Arrange
        using GpuSession session = Session();
        EngineProbe.RequirePatch("0042");   // built with the fault hub that finds a listener by its id
        WebGpuFaultListener listener = WebGpuFaultListener.Attach(session.Device);
        ulong id = listener.Id;
        List<string> heard = new List<string>();
        listener.UncapturedError += (type, _) => heard.Add("error " + type);
        listener.DeviceLost += (reason, _) => heard.Add("lost " + reason);
        WebGpu.DeviceDestroy(session.Device);
        EngineProbe.Poll(session.Device);

        //Act
        EngineProbe.ProvokeValidationError(session.Device, "heard-by-the-listener");
        listener.Dispose();
        EngineProbe.ProvokeValidationError(session.Device, "heard-by-nobody");
        Status stillSubscribed = WebGpu.CodebrixDeviceRemoveFaultListener(session.Device, id);

        //Assert
        heard.Should().Equal("lost Destroyed", "error Validation");
        session.UncapturedErrors.Should().BeEmpty("webgpu.h: the owner's callback does not run after the loss");
        listener.Id.Should().Be(0UL);
        stillSubscribed.Should().Be(Status.Error);
        EngineProbe.CountLogged("an error of a lost device", "heard-by-nobody").Should().Be(1);
        EngineProbe.CountLogged("heard-by-the-listener").Should().Be(0, "a listener heard it");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void an_error_after_the_last_release_reaches_the_listener_or_the_log(bool attached)
    {
        //Arrange
        using GpuSession session = Session();
        EngineProbe.RequirePatch("0042");
        string label = "late-buffer-" + attached;
        List<string> owner = new List<string>();
        List<string> heard = new List<string>();
        GCHandle ownerHandle = GCHandle.Alloc(owner);
        DeviceDescriptor descriptor = default;
        descriptor.UncapturedErrorCallbackInfo.Callback = &OnOwnerError;
        descriptor.UncapturedErrorCallbackInfo.Userdata1 = (void*)GCHandle.ToIntPtr(ownerHandle);
        Device device = GpuSession.RequestDevice(session.Instance, session.Adapter, &descriptor, out string message);
        Assert.False(device.IsNull, message);
        using WgpuUtf8String text = new WgpuUtf8String(label);
        BufferDescriptor bufferDescriptor = new BufferDescriptor { Label = text.View, Usage = BufferUsage.CopyDst, Size = 16 };
        Buffer buffer = WebGpu.DeviceCreateBuffer(device, &bufferDescriptor);
        WebGpuFaultListener listener = WebGpuFaultListener.Attach(device);
        listener.UncapturedError += (type, _) => heard.Add("error " + type);
        if (!attached) listener.Dispose();

        //Act
        WebGpu.DeviceRelease(device);
        WebGpu.BufferUnmap(buffer);
        WebGpu.BufferRelease(buffer);
        listener.Dispose();
        ownerHandle.Free();

        //Assert
        owner.Should().BeEmpty();
        heard.Should().Equal(attached ? ["error Validation"] : []);
        EngineProbe.CountLogged("an error of a lost device", label).Should().Be(attached ? 0 : 1);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnOwnerError(Device* device, ErrorType type, StringView message, void* userdata1, void* userdata2)
        => ((List<string>)GCHandle.FromIntPtr((IntPtr)userdata1).Target).Add("error " + type);

    // Disposing a listener after the last release of its device, or during it, was a use of freed memory, which only shows
    // when freed memory is overwritten: the scenarios run in a process of their own, which glibc does that for (Linux;
    // elsewhere they just run).
    [Theory]
    [InlineData(nameof(DisposeAfterTheRelease))]
    [InlineData(nameof(DisposeAfterDestroyAndRelease))]
    [InlineData(nameof(DisposeAfterTheReleaseOfAnAlreadyLostDevice))]
    [InlineData(nameof(DisposeDuringTheRelease))]
    public void a_listener_can_be_disposed_after_or_during_the_last_release_of_its_device(string scenario)
    {
        //Arrange
        using (GpuSession session = Session())
        {
            EngineProbe.RequirePatch("0042");
        }

        string child = Environment.GetEnvironmentVariable(ChildVariable);
        if (child != null)
        {
            if (child == scenario) Run(scenario);
            return;
        }

        ProcessStartInfo start = new ProcessStartInfo(Environment.ProcessPath) { RedirectStandardOutput = true, RedirectStandardError = true };
        string assembly = typeof(WebGpuFaultListenerTests).Assembly.Location;
        if (!IsAppHostOf(start.FileName, assembly)) start.ArgumentList.Add(assembly);
        start.ArgumentList.Add("-method");
        start.ArgumentList.Add(typeof(WebGpuFaultListenerTests).FullName + "." + nameof(a_listener_can_be_disposed_after_or_during_the_last_release_of_its_device));
        start.Environment[ChildVariable] = scenario;
        start.Environment["GLIBC_TUNABLES"] = "glibc.malloc.perturb=165:glibc.malloc.tcache_count=0";

        //Act
        StringBuilder output = new StringBuilder();
        using Process process = new Process { StartInfo = start };
        DataReceivedEventHandler collect = (_, line) =>
        {
            lock (output) output.AppendLine(line.Data);
        };
        process.OutputDataReceived += collect;
        process.ErrorDataReceived += collect;
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();
        string text = output.ToString();

        //Assert
        process.ExitCode.Should().Be(0, text);
        text.Should().Contain("Total: 4").And.Contain("Failed: 0");
    }

    // The tests run in their own program (<assembly>.exe on Windows, <assembly> without an extension elsewhere) or in
    // "dotnet <assembly>.dll". Only the second is told the assembly. The names are compared whole: without an extension,
    // Path.GetFileNameWithoutExtension would take ".Tests" for one.
    private static bool IsAppHostOf(string program, string assembly)
    {
        string name = Path.GetFileNameWithoutExtension(assembly);
        string file = Path.GetFileName(program);
        return file.Equals(name, StringComparison.OrdinalIgnoreCase) || file.Equals(name + ".exe", StringComparison.OrdinalIgnoreCase);
    }

    private static void Run(string scenario)
    {
        using GpuSession session = Session();
        switch (scenario)
        {
            case nameof(DisposeAfterTheRelease):
                DisposeAfterTheRelease(session);
                break;
            case nameof(DisposeAfterDestroyAndRelease):
                DisposeAfterDestroyAndRelease(session);
                break;
            case nameof(DisposeAfterTheReleaseOfAnAlreadyLostDevice):
                DisposeAfterTheReleaseOfAnAlreadyLostDevice(session);
                break;
            default:
                DisposeDuringTheRelease(session);
                break;
        }
    }

    private static Device RequestDevice(GpuSession session)
    {
        Device device = GpuSession.RequestDevice(session.Instance, session.Adapter, null, out string message);
        Assert.False(device.IsNull, message);
        return device;
    }

    private static WebGpuFaultListener Listen(Device device, List<string> heard)
    {
        WebGpuFaultListener listener = WebGpuFaultListener.Attach(device);
        listener.DeviceLost += (reason, _) => heard.Add("lost " + reason);
        return listener;
    }

    private static void DisposeAfterTheRelease(GpuSession session)
    {
        List<string> heard = new List<string>();
        Device device = RequestDevice(session);
        WebGpuFaultListener listener = Listen(device, heard);
        WebGpu.DeviceRelease(device);
        listener.Dispose();
        heard.Should().Equal("lost Destroyed");
    }

    private static void DisposeAfterDestroyAndRelease(GpuSession session)
    {
        List<string> heard = new List<string>();
        Device device = RequestDevice(session);
        WebGpuFaultListener listener = Listen(device, heard);
        WebGpu.DeviceDestroy(device);
        EngineProbe.Poll(device);
        WebGpu.DeviceRelease(device);
        listener.Dispose();
        heard.Should().Equal("lost Destroyed");
    }

    // The loss was reported before the listener came, and no poll tells it: it never hears of the loss.
    private static void DisposeAfterTheReleaseOfAnAlreadyLostDevice(GpuSession session)
    {
        List<string> heard = new List<string>();
        Device device = RequestDevice(session);
        WebGpu.DeviceDestroy(device);
        EngineProbe.Poll(device);
        WebGpuFaultListener listener = Listen(device, heard);
        WebGpu.DeviceRelease(device);
        listener.Dispose();
        heard.Should().BeEmpty();
    }

    private static void DisposeDuringTheRelease(GpuSession session)
    {
        for (int round = 0; round < 60; round++)
        {
            Device device = RequestDevice(session);
            List<string> heard = new List<string>();
            WebGpuFaultListener listener = Listen(device, heard);
            using Barrier start = new Barrier(2);
            Thread releasing = new Thread(() =>
            {
                start.SignalAndWait();
                WebGpu.DeviceRelease(device);
            });
            releasing.Start();
            start.SignalAndWait();
            Thread.SpinWait(round * 200);
            listener.Dispose();
            int heardAtDispose = heard.Count;
            releasing.Join();
            heard.Count.Should().Be(heardAtDispose, "no handler runs after Dispose has returned");
        }
    }

    [Fact]
    public void the_raw_functions_refuse_bad_input()
    {
        //Arrange
        using GpuSession session = Session();
        CodebrixFaultCallbacks none = default;

        //Act
        ulong noCallbacks = WebGpu.CodebrixDeviceAddFaultListener(session.Device, &none);
        ulong noStruct = WebGpu.CodebrixDeviceAddFaultListener(session.Device, null);
        Status unknownId = WebGpu.CodebrixDeviceRemoveFaultListener(session.Device, 0xFFFF_FFFF_FFFFUL);
        Status nullDevice = WebGpu.CodebrixDeviceRemoveFaultListener(Device.Null, 0xFFFF_FFFF_FFFFUL);
        Action attachNull = () => WebGpuFaultListener.Attach(Device.Null);

        //Assert
        noCallbacks.Should().Be(0UL);
        noStruct.Should().Be(0UL);
        unknownId.Should().Be(Status.Error);
        nullDevice.Should().Be(Status.Error);
        attachNull.Should().Throw<ArgumentException>();
    }
}
