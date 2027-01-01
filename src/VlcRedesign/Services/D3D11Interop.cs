using System.Runtime.InteropServices;
using global::Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace VlcRedesign.Services;

/// <summary>
/// The few Direct3D 11 / DXGI / WinRT-interop calls screen capture needs, through raw COM vtables (no extra packages).
/// Every pointer here is an owned COM reference; whoever holds it calls <see cref="Com.Release"/>.
/// </summary>
internal static unsafe partial class D3D11
{
    public const int DXGI_FORMAT_B8G8R8A8_UNORM = 87;
    private const int D3D_DRIVER_TYPE_HARDWARE = 1;
    private const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20, D3D11_SDK_VERSION = 7;
    private const uint D3D11_USAGE_DEFAULT = 0, D3D11_USAGE_STAGING = 3, D3D11_CPU_ACCESS_READ = 0x20000, D3D11_MAP_READ = 1;

    private static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid IID_ID3D10Multithread = new("9b7e4e00-342c-4106-a19f-4f2704f689f0");
    public static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private static readonly Guid IID_IDirect3DDxgiInterfaceAccess = new("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1");

    [StructLayout(LayoutKind.Sequential)]
    public struct TextureDesc
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Box { public uint Left, Top, Front, Right, Bottom, Back; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SubresourceData { public void* SysMem; public uint SysMemPitch, SysMemSlicePitch; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Mapped { public byte* Data; public uint RowPitch, DepthPitch; }

    [LibraryImport("d3d11.dll")]
    private static partial int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, int* featureLevels,
        uint levels, uint sdkVersion, IntPtr* device, int* featureLevel, IntPtr* context);

    [LibraryImport("d3d11.dll")]
    private static partial int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, IntPtr* graphicsDevice);

    /// <summary>A hardware device on the default adapter that can share BGRA textures with Windows.Graphics.Capture.</summary>
    public static void CreateDevice(out IntPtr device, out IntPtr context, out IDirect3DDevice winrtDevice)
    {
        IntPtr d = 0, c = 0, dxgi = 0, inspectable = 0;
        int level;
        int* levels = stackalloc int[] { 0xb100, 0xb000, 0xa100, 0xa000 }; // 11.1, 11.0, 10.1, 10.0
        try
        {
            Com.Check(D3D11CreateDevice(0, D3D_DRIVER_TYPE_HARDWARE, 0, D3D11_CREATE_DEVICE_BGRA_SUPPORT, levels, 4, D3D11_SDK_VERSION, &d, &level, &c),
                "D3D11CreateDevice");
            // WGC's pool and this process use the immediate context from different threads.
            if (Com.TryQuery(d, IID_ID3D10Multithread, out var mt) || Com.TryQuery(c, IID_ID3D10Multithread, out mt))
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Com.Slot(mt, 5))(mt, 1); // SetMultithreadProtected(TRUE)
                Com.Release(mt);
            }
            dxgi = Com.Query(d, IID_IDXGIDevice);
            Com.Check(CreateDirect3D11DeviceFromDXGIDevice(dxgi, &inspectable), "CreateDirect3D11DeviceFromDXGIDevice");
            winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
            device = d;
            context = c;
            d = c = 0;
        }
        finally
        {
            Com.Release(inspectable);
            Com.Release(dxgi);
            Com.Release(c);
            Com.Release(d);
        }
    }

    /// <summary>A BGRA texture: GPU-only (DEFAULT, filled with opaque black) or a CPU-readable staging copy.</summary>
    public static IntPtr CreateTexture(IntPtr device, int width, int height, bool staging)
    {
        var desc = new TextureDesc
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1, Format = DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleCount = 1, Usage = staging ? D3D11_USAGE_STAGING : D3D11_USAGE_DEFAULT,
            CpuAccessFlags = staging ? D3D11_CPU_ACCESS_READ : 0,
        };
        IntPtr tex = 0;
        if (staging)
        {
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, TextureDesc*, SubresourceData*, IntPtr*, int>)Com.Slot(device, 5))(device, &desc, null, &tex),
                "CreateTexture2D");
            return tex;
        }
        // Gaps between screens stay black, so the initial contents are defined instead of left to the driver.
        nuint bytes = (nuint)width * (nuint)height * 4;
        uint* black = (uint*)NativeMemory.Alloc(bytes);
        try
        {
            new Span<uint>(black, width * height).Fill(0xFF000000);
            var init = new SubresourceData { SysMem = black, SysMemPitch = (uint)width * 4 };
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, TextureDesc*, SubresourceData*, IntPtr*, int>)Com.Slot(device, 5))(device, &desc, &init, &tex),
                "CreateTexture2D");
        }
        finally { NativeMemory.Free(black); }
        return tex;
    }

    public static TextureDesc Describe(IntPtr texture)
    {
        TextureDesc d;
        ((delegate* unmanaged[Stdcall]<IntPtr, TextureDesc*, void>)Com.Slot(texture, 10))(texture, &d);
        return d;
    }

    public static void CopyRegion(IntPtr context, IntPtr dst, int x, int y, IntPtr src, Box box) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, Box*, void>)Com.Slot(context, 46))(
            context, dst, 0, (uint)x, (uint)y, 0, src, 0, &box);

    public static void CopyResource(IntPtr context, IntPtr dst, IntPtr src) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)Com.Slot(context, 47))(context, dst, src);

    public static Mapped Map(IntPtr context, IntPtr resource)
    {
        Mapped m;
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, Mapped*, int>)Com.Slot(context, 14))(context, resource, 0, (int)D3D11_MAP_READ, 0, &m),
            "Map");
        return m;
    }

    public static void Unmap(IntPtr context, IntPtr resource) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Com.Slot(context, 15))(context, resource, 0);

    /// <summary>The ID3D11Texture2D behind a WinRT surface (a capture frame), as an owned reference.</summary>
    public static IntPtr TextureOf(IDirect3DSurface surface)
    {
        var abi = ((IWinRTObject)surface).NativeObject.ThisPtr;
        var access = Com.Query(abi, IID_IDirect3DDxgiInterfaceAccess);
        try
        {
            IntPtr tex = 0;
            var iid = IID_ID3D11Texture2D;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Com.Slot(access, 3))(access, &iid, &tex), "GetInterface");
            return tex;
        }
        finally { Com.Release(access); }
    }
}

/// <summary>Raw COM reference helpers.</summary>
internal static unsafe class Com
{
    public static void* Slot(IntPtr obj, int index) => (*(void***)obj)[index];

    public static void Release(IntPtr p)
    {
        if (p != 0) Marshal.Release(p);
    }

    public static IntPtr Query(IntPtr obj, Guid iid)
    {
        Check(Marshal.QueryInterface(obj, in iid, out var p), "QueryInterface");
        return p;
    }

    public static bool TryQuery(IntPtr obj, Guid iid, out IntPtr p) => Marshal.QueryInterface(obj, in iid, out p) >= 0 && p != 0;

    public static void Check(int hr, string what)
    {
        if (hr < 0) throw new COMException($"{what} failed (0x{hr:X8})", hr);
    }
}
