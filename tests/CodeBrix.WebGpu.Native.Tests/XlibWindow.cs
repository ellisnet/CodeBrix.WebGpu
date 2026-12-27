using System;
using System.Runtime.InteropServices;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>A real, never shown Xlib window for the surface tests: Linux with an X display only.</summary>
internal sealed unsafe class XlibWindow : IDisposable
{
    private const string Library = "libX11.so.6";
    private const uint Size = 64;
    private readonly IntPtr display;

    private XlibWindow(IntPtr display)
    {
        this.display = display;
        Window = XCreateSimpleWindow(display, XDefaultRootWindow(display), 0, 0, Size, Size, 0, 0, 0);
        XSync(display, 0);
    }

    /// <summary>The Xlib display.</summary>
    public void* Display => (void*)display;

    /// <summary>The window id.</summary>
    public nuint Window { get; }

    /// <summary>Opens a window of 64 by 64 pixels, or skips the test with the reason.</summary>
    /// <returns>The window.</returns>
    public static XlibWindow OpenOrSkip()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")), "Needs Linux with an X display (DISPLAY).");
        IntPtr display = IntPtr.Zero;
        try
        {
            display = XOpenDisplay(IntPtr.Zero);
        }
        catch (DllNotFoundException)
        {
            // No Xlib: the same as no display.
        }

        Assert.SkipWhen(display == IntPtr.Zero, "XOpenDisplay failed (no X server reachable).");
        return new XlibWindow(display);
    }

    /// <summary>Creates a surface over the window.</summary>
    /// <param name="instance">The instance.</param>
    /// <returns>The surface.</returns>
    public Surface CreateSurface(Instance instance)
    {
        SurfaceSourceXlibWindow source = new SurfaceSourceXlibWindow { Display = Display, Window = Window };
        source.Chain.SType = SurfaceSourceXlibWindow.StructType;
        SurfaceDescriptor descriptor = new SurfaceDescriptor { NextInChain = &source.Chain };
        return WebGpu.InstanceCreateSurface(instance, &descriptor);
    }

    /// <summary>Destroys the window and closes the display.</summary>
    public void Dispose()
    {
        XDestroyWindow(display, Window);
        XCloseDisplay(display);
    }

    [DllImport(Library)]
    private static extern IntPtr XOpenDisplay(IntPtr name);

    [DllImport(Library)]
    private static extern nuint XDefaultRootWindow(IntPtr display);

    [DllImport(Library)]
    private static extern nuint XCreateSimpleWindow(IntPtr display, nuint parent, int x, int y, uint width, uint height, uint borderWidth, nuint border, nuint background);

    [DllImport(Library)]
    private static extern int XSync(IntPtr display, int discard);

    [DllImport(Library)]
    private static extern int XDestroyWindow(IntPtr display, nuint window);

    [DllImport(Library)]
    private static extern int XCloseDisplay(IntPtr display);
}
