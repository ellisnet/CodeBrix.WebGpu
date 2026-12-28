using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// The devices of the subgroup tests: one on this platform's backend (Vulkan, or Metal on macOS) and, on Windows, one on
/// Direct3D 12, whose HLSL only those tests can prove. Both have <see cref="FeatureName.Subgroups" />, and
/// <see cref="FeatureName.ShaderF16" /> where the adapter offers it.
/// </summary>
public sealed class SubgroupFixture : IDisposable
{
    /// <summary>The name of the device on <see cref="GpuSession.PlatformBackend" />.</summary>
    public const string Platform = "platform";

    /// <summary>The name of the Direct3D 12 device.</summary>
    public const string Direct3D12 = "D3D12";

    private readonly Dictionary<string, GpuSession> sessions = new Dictionary<string, GpuSession>();

    /// <summary>The names of the devices this operating system has tests for.</summary>
    public static IReadOnlyList<string> Names { get; } = OperatingSystem.IsWindows() ? new[] { Platform, Direct3D12 } : new[] { Platform };

    /// <summary>Gets a device, or skips the test, with the reason, when the machine has none with subgroups.</summary>
    /// <param name="name">One of <see cref="Names" />.</param>
    /// <returns>The session.</returns>
    public GpuSession Require(string name)
    {
        if (!sessions.TryGetValue(name, out GpuSession session))
        {
            session = Create(name, FeatureName.Subgroups, FeatureName.ShaderF16);
            if (session.SkipReason != null)
            {
                session.Dispose();
                session = Create(name, FeatureName.Subgroups);
            }

            sessions.Add(name, session);
        }

        EngineProbe.RequirePatch("0039");
        Assert.SkipWhen(session.SkipReason != null, session.SkipReason ?? string.Empty);
        session.ClearUncapturedErrors();
        return session;
    }

    /// <summary>Releases the devices.</summary>
    public void Dispose()
    {
        foreach (GpuSession session in sessions.Values) session.Dispose();
    }

    private static GpuSession Create(string name, params FeatureName[] features)
    {
        if (name != Direct3D12) return GpuSession.CreateWithFeatures(features);
        string dxc = FindShaderCompiler();
        Assert.SkipWhen(dxc == null, "Direct3D 12 has subgroups only with the DirectX shader compiler, and there is no dxcompiler.dll beside a Windows SDK's tools or named by CODEBRIX_DXC_PATH.");
        return GpuSession.CreateForDirect3D12(dxc, features);
    }

    /// <summary>Finds a <c>dxcompiler.dll</c>: CODEBRIX_DXC_PATH, or the one of the newest Windows SDK.</summary>
    /// <returns>Its path, or null.</returns>
    internal static string FindShaderCompiler()
    {
        string named = Environment.GetEnvironmentVariable("CODEBRIX_DXC_PATH");
        if (!string.IsNullOrEmpty(named)) return named;
        string tools = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Windows Kits", "10", "bin");
        if (!Directory.Exists(tools)) return null;
        string architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        return Directory.EnumerateDirectories(tools, "10.*")
            .OrderByDescending(folder => Version.TryParse(Path.GetFileName(folder), out Version version) ? version : new Version())
            .Select(folder => Path.Combine(folder, architecture, "dxcompiler.dll"))
            .FirstOrDefault(File.Exists);
    }
}
