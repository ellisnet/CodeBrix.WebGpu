using System;
using System.Runtime.InteropServices;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// <see cref="Dx12Compiler.Dxc" /> without a path (wgpu-native-tools/patches/0040): the engine looks for
/// <c>dxcompiler.dll</c> where Windows looks for DLLs. Windows only; skips, with the reason, when the machine has no
/// Direct3D 12 adapter or no <c>dxcompiler.dll</c>.
/// </summary>
public class ShaderCompilerPathTests
{
    [Theory]
    [InlineData("undefined")]
    [InlineData("zeroed")]
    [InlineData("no characters")]
    public void a_compiler_without_a_path_is_looked_for_by_name(string path)
    {
        //Arrange
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Direct3D 12 exists on Windows only.");
        EngineProbe.RequirePatch("0040");
        string compiler = SubgroupFixture.FindShaderCompiler();
        Assert.SkipWhen(compiler == null, "There is no dxcompiler.dll beside a Windows SDK's tools or named by CODEBRIX_DXC_PATH.");
        using (GpuSession named = GpuSession.CreateForDirect3D12(compiler))
        {
            Assert.SkipWhen(named.SkipReason != null, named.SkipReason ?? string.Empty);
        }

        using WgpuUtf8String text = new WgpuUtf8String(string.Empty);
        StringView view = path switch
        {
            "undefined" => WgpuString.Null,
            "zeroed" => default,
            _ => text.View,
        };

        // Windows finds a DLL by its name when the process has already loaded it.
        IntPtr library = NativeLibrary.Load(compiler);
        try
        {
            //Act
            using GpuSession session = GpuSession.CreateForDirect3D12(view);

            //Assert
            session.SkipReason.Should().BeNull();
            session.Device.IsNull.Should().BeFalse();
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }
}
