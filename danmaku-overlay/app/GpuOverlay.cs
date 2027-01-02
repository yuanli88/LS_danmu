// GpuOverlay.cs - GPU danmaku overlay engine (the only renderer; the old DIB engine was removed).
//
// D3D11 + Direct2D 1.1 + DirectComposition on a bare Win32 window
// (WS_POPUP|WS_VISIBLE, ex = NOREDIRECTIONBITMAP|LAYERED|TOPMOST|TOOLWINDOW|
// NOACTIVATE|TRANSPARENT + SetLayeredWindowAttributes(0,255,LWA_ALPHA),
// WM_NCHITTEST -> HTTRANSPARENT). Pure .NET Framework COM interop
// and P/Invoke, no third-party packages. Compiled by Windows PowerShell 5.1
// Add-Type -Path ... -ReferencedAssemblies 'System.Drawing' (C# 5).
//
// Keep this file ASCII-only: all non-ASCII text (demo words) uses \uXXXX escapes.
//
// Behaviour contract (originally ported from the removed DIB engine; see docs/NOTES-gpu-parity.md):
//   Run(fontSize, speed, maxItems, opacity, margin, region, demo, demoInterval,
//       wantStats, feedPath, statsPath, cfgPath) -> exit code
//   - window, DPI awareness, lanes, feed cursor/prime/truncate, queue limit 60,
//     queuePolicy queue (head-of-line) / drop, laneGap, maxItems, opacity byte
//     quantization (byte)(opacity*255), 120/70/500/3000ms timers, stats file
//     (renderer = "gpu") and -Stats stdout lines keep the original DIB-era contract.
//   - text tile pipeline is the same GDI+ one as DibOverlay.MakeTile (YaHei
//     Regular, Pad=8, black text -> r=3 two-pass box blur -> white text ->
//     premultiplied), then uploaded once per bubble as an ID2D1Bitmap1.
//     O8: the render thread only measures/truncates with one reusable
//     Graphics and looks up an LRU cache (key text+"|"+fontSize -> finished
//     premultiplied BGRA, <=400 entries and <=16MB); on a miss a background
//     producer thread ("danmaku-tile", BelowNormal, own Font) rasterizes the
//     tile and the render thread attaches it on a later frame (items with
//     Bmp==null are skipped by DrawFrame). Same-key requests share one job.
//     If the producer is unavailable the render thread rasterizes
//     synchronously with the old MakeTile path.
//   - whole-layer opacity: IDCompositionEffectGroup::SetOpacity on the root
//     visual with QuantizedAlpha(opacity) = (byte)(opacity*255)/255; if the
//     effect group cannot be used it degrades to DrawBitmap(opacity=alpha).
//
// GPU-specific decisions (user-approved; pacing revised 2026-12-20, CHANGELOG 51):
//   - Active frames (bubbles on screen, plus the one clear frame when they
//     leave) are paced by Present(1, 0) on a 3-buffer flip-model composition
//     swapchain: DXGI blocks until the compositor takes the frame on a vblank
//     boundary, so the loop advances one display refresh per frame. The old
//     Present(0, 0) on 2 buffers plus a separate compositor-clock wait blocked
//     inside Present for 12-57ms (present-queue back-pressure), stretching
//     frame gaps to 12/18/24ms and making Move(dt) jump.
//   - O11 (CHANGELOG 69/70): optional reduced present cadence via env
//     DANMAKU_GPU_PRESENT = full (default, 1/1, unchanged) | half (1/2,
//     legacy alias) | m/n with integers 1 <= m < n <= 16 (e.g. 3/5 =
//     ~99fps at 165Hz); invalid values fall back to full. If presentDen >
//     presentNum, after an active frame was presented and counted, the
//     render thread waits for the compositor clock (pure wait, no
//     Present(0,0)): in full mode Present(1,0) itself blocks until the
//     vblank, but once the thread waits, Present returns immediately after
//     queueing and the first tick is the vblank that displays the frame just
//     submitted - so 1 + skips ticks are needed (display tick + skipped
//     vblanks). Skips are spread evenly with a Bresenham-style accumulator
//     (every presentNum frames skip presentDen - presentNum vblanks total):
//     half = 1 skip every frame (2 ticks); 3/5 = skips 0,1,1,0,1,1... (5 ticks
//     per 3 frames); 1/4 = 3 skips every frame. The counters
//     (pacedFrames/pacedTotal/fps) count one per submitted frame and the
//     slow-frame threshold is max(34ms, 25ms * den / num) (full 34, half 50,
//     3/5 41.67). Idle pacing is unchanged.
//   - Idle: when no bubble is on screen and the previous frame was already
//     cleared, the loop neither redraws nor Presents. When the screen goes from
//     non-empty to empty one clear+Present+Commit is issued. While idle the
//     loop waits for the next compositor clock tick: DCompositionWaitForCompositorClock
//     (dcomp.dll, Win11 22000+) with a 100ms timeout. If the export is missing,
//     the call throws, or 8 consecutive waits fail/time out, idle pacing falls
//     back to a 90fps timer wait (round(1000/90 - used) ms). Message loop,
//     hotkey, config polling, feed polling and stats keep running.
//   - stats "fps" = render cadence counter per real elapsed ms * 1000: one count
//     per presented frame while active, one per idle compositor/timer tick
//     while idle, so it tracks the refresh cadence and never drops to 0 while
//     idle. The counter is reset only after a successful stats write.
//   - Positions integrate speed*dt/1000 with dt = real elapsed ms since the
//     previous tick, independent of the pacing frequency.
//
// Exit codes:
//   0  normal exit (Ctrl+Alt+D hotkey or WM_CLOSE)
//   10 GPU initialization failed (D3D11 / DXGI / D2D / DComp / window / font);
//      this is the ONLY case that returns 10 so the launcher can fall back to DIB
//   2  EndDraw failed (e.g. D2DERR_RECREATE_TARGET)   3  Present failed
//      (e.g. DXGI_ERROR_DEVICE_REMOVED / RESET)         4  DComp Commit failed
//
// Set environment variable DANMAKU_GPU_DEBUG=1 for verbose [gpu] logs.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// ===========================================================================
// COM interfaces. Method names carry the 0-based vtable slot (Mxx_) so the
// layout is auditable. Slots verified against the Windows SDK 10.0.16299
// headers (d2d1.h / d2d1_1.h / dxgi.h / dxgi1_2.h / dcomp.h).
// Only the methods that are actually called have real signatures; the rest
// are slot placeholders that are never invoked.
// ===========================================================================

[ComImport, Guid("db6f6ddb-ac77-4e88-8253-819df9bbf140"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ID3D11Device { }

// IDXGIAdapter1: IDXGIAdapter (GetParent=6, EnumOutputs=7, GetDesc=8) + slot 9
// GetDesc1 (needed for the software-adapter flag).
[ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDXGIAdapter1
{
    [PreserveSig] IntPtr M03_SetPrivateData();
    [PreserveSig] IntPtr M04_SetPrivateDataInterface();
    [PreserveSig] IntPtr M05_GetPrivateData();
    [PreserveSig] int M06_GetParent(ref Guid riid, out IDXGIFactory2 parent);
    [PreserveSig] IntPtr M07_EnumOutputs();
    [PreserveSig] int M08_GetDesc(out DXGI_ADAPTER_DESC desc);
    [PreserveSig] IntPtr M09_CheckInterfaceSupport();
    [PreserveSig] int M10_GetDesc1(out DXGI_ADAPTER_DESC1 desc);
}

// IDXGIFactory1: IDXGIFactory (slots 7..11 placeholders) + slot 12 EnumAdapters1
// + IsCurrent (13). Only EnumAdapters1 is called.
[ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDXGIFactory1
{
    [PreserveSig] IntPtr M03_SetPrivateData();
    [PreserveSig] IntPtr M04_SetPrivateDataInterface();
    [PreserveSig] IntPtr M05_GetPrivateData();
    [PreserveSig] IntPtr M06_GetParent();
    [PreserveSig] IntPtr M07_EnumAdapters();
    [PreserveSig] IntPtr M08_MakeWindowAssociation();
    [PreserveSig] IntPtr M09_GetWindowAssociation();
    [PreserveSig] IntPtr M10_CreateSwapChain();
    [PreserveSig] IntPtr M11_CreateSoftwareAdapter();
    [PreserveSig] int M12_EnumAdapters1(int index, out IDXGIAdapter1 adapter);
    [PreserveSig] IntPtr M13_IsCurrent();
}

// IDXGIFactory6 (Win10 1803+): adds EnumAdapterByGpuPreference at slot 29.
// Queried from IDXGIFactory1; a failed QI falls back to EnumAdapters1.
[ComImport, Guid("c1b6694f-ff09-44a9-b03c-77900a0a1d17"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDXGIFactory6
{
    [PreserveSig] IntPtr M03_SetPrivateData();
    [PreserveSig] IntPtr M04_SetPrivateDataInterface();
    [PreserveSig] IntPtr M05_GetPrivateData();
    [PreserveSig] IntPtr M06_GetParent();
    [PreserveSig] IntPtr M07_EnumAdapters();
    [PreserveSig] IntPtr M08_MakeWindowAssociation();
    [PreserveSig] IntPtr M09_GetWindowAssociation();
    [PreserveSig] IntPtr M10_CreateSwapChain();
    [PreserveSig] IntPtr M11_CreateSoftwareAdapter();
    [PreserveSig] IntPtr M12_EnumAdapters1();
    [PreserveSig] IntPtr M13_IsCurrent();
    [PreserveSig] IntPtr M14_IsWindowedStereoEnabled();
    [PreserveSig] IntPtr M15_CreateSwapChainForHwnd();
    [PreserveSig] IntPtr M16_CreateSwapChainForCoreWindow();
    [PreserveSig] IntPtr M17_GetSharedResourceAdapterLuid();
    [PreserveSig] IntPtr M18_RegisterStereoStatusWindow();
    [PreserveSig] IntPtr M19_RegisterStereoStatusEvent();
    [PreserveSig] IntPtr M20_UnregisterStereoStatus();
    [PreserveSig] IntPtr M21_RegisterOcclusionStatusWindow();
    [PreserveSig] IntPtr M22_RegisterOcclusionStatusEvent();
    [PreserveSig] IntPtr M23_UnregisterOcclusionStatus();
    [PreserveSig] IntPtr M24_CreateSwapChainForComposition();
    [PreserveSig] IntPtr M25_GetCreationFlags();
    [PreserveSig] IntPtr M26_EnumAdapterByLuid();
    [PreserveSig] IntPtr M27_EnumWarpAdapter();
    [PreserveSig] IntPtr M28_GetParent();
    [PreserveSig] int M29_EnumAdapterByGpuPreference(int index, int gpuPreference, ref Guid riid, out IDXGIAdapter1 adapter);
}

[ComImport, Guid("2411e7e1-12ac-4ccf-bd14-9798e8534dc0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDXGIAdapter
{
    // IDXGIObject: slots 3..6
    [PreserveSig] IntPtr M03_SetPrivateData();
    [PreserveSig] IntPtr M04_SetPrivateDataInterface();
    [PreserveSig] IntPtr M05_GetPrivateData();
    [PreserveSig] int M06_GetParent(ref Guid riid, out IDXGIFactory2 parent);
    // IDXGIAdapter: slot 8 (slot 7 is EnumOutputs)
    [PreserveSig] IntPtr M07_EnumOutputs();
    [PreserveSig] int M08_GetDesc(out DXGI_ADAPTER_DESC desc);
}

[ComImport, Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDXGIDevice
{
    // IDXGIObject: slots 3..6
    [PreserveSig] IntPtr M03_SetPrivateData();
    [PreserveSig] IntPtr M04_SetPrivateDataInterface();
    [PreserveSig] IntPtr M05_GetPrivateData();
    [PreserveSig] IntPtr M06_GetParent();
    // IDXGIDevice: slot 7
    [PreserveSig] int M07_GetAdapter(out IDXGIAdapter adapter);
}

[ComImport, Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDXGIFactory2
{
    // IDXGIObject: slots 3..6
    [PreserveSig] IntPtr M03_SetPrivateData();
    [PreserveSig] IntPtr M04_SetPrivateDataInterface();
    [PreserveSig] IntPtr M05_GetPrivateData();
    [PreserveSig] IntPtr M06_GetParent();
    // IDXGIFactory: slots 7..11
    [PreserveSig] IntPtr M07_EnumAdapters();
    [PreserveSig] IntPtr M08_MakeWindowAssociation();
    [PreserveSig] IntPtr M09_GetWindowAssociation();
    [PreserveSig] IntPtr M10_CreateSwapChain();
    [PreserveSig] IntPtr M11_CreateSoftwareAdapter();
    // IDXGIFactory1: slots 12..13
    [PreserveSig] IntPtr M12_EnumAdapters1();
    [PreserveSig] IntPtr M13_IsCurrent();
    // IDXGIFactory2: slots 14..23 placeholders, slot 24 = CreateSwapChainForComposition
    [PreserveSig] IntPtr M14_IsWindowedStereoEnabled();
    [PreserveSig] IntPtr M15_CreateSwapChainForHwnd();
    [PreserveSig] IntPtr M16_CreateSwapChainForCoreWindow();
    [PreserveSig] IntPtr M17_GetSharedResourceAdapterLuid();
    [PreserveSig] IntPtr M18_RegisterStereoStatusWindow();
    [PreserveSig] IntPtr M19_RegisterStereoStatusEvent();
    [PreserveSig] IntPtr M20_UnregisterStereoStatus();
    [PreserveSig] IntPtr M21_RegisterOcclusionStatusWindow();
    [PreserveSig] IntPtr M22_RegisterOcclusionStatusEvent();
    [PreserveSig] IntPtr M23_UnregisterOcclusionStatus();
    [PreserveSig] int M24_CreateSwapChainForComposition([MarshalAs(UnmanagedType.IUnknown)] object device,
        ref DXGI_SWAP_CHAIN_DESC1 desc, IntPtr restrictToOutput, out IDXGISwapChain1 swapChain);
}

[ComImport, Guid("790a45f7-0d42-4876-983a-0a55cfe6f4aa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDXGISwapChain1
{
    // IDXGIObject: slots 3..6
    [PreserveSig] IntPtr M03_SetPrivateData();
    [PreserveSig] IntPtr M04_SetPrivateDataInterface();
    [PreserveSig] IntPtr M05_GetPrivateData();
    [PreserveSig] IntPtr M06_GetParent();
    // IDXGIDeviceSubObject: slot 7
    [PreserveSig] IntPtr M07_GetDevice();
    // IDXGISwapChain: slots 8..9
    [PreserveSig] int M08_Present(uint syncInterval, uint flags);
    [PreserveSig] int M09_GetBuffer(uint buffer, ref Guid riid, out IntPtr surface);
}

[ComImport, Guid("bb12d362-daee-4b9a-aa1d-14ba401cfa1f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ID2D1Factory1
{
    // ID2D1Factory: slots 3..16 (placeholders)
    [PreserveSig] IntPtr M03_ReloadSystemMetrics();
    [PreserveSig] IntPtr M04_GetDesktopDpi();
    [PreserveSig] IntPtr M05_CreateRectangleGeometry();
    [PreserveSig] IntPtr M06_CreateRoundedRectangleGeometry();
    [PreserveSig] IntPtr M07_CreateEllipseGeometry();
    [PreserveSig] IntPtr M08_CreateGeometryGroup();
    [PreserveSig] IntPtr M09_CreateTransformedGeometry();
    [PreserveSig] IntPtr M10_CreatePathGeometry();
    [PreserveSig] IntPtr M11_CreateStrokeStyle();
    [PreserveSig] IntPtr M12_CreateDrawingStateBlock();
    [PreserveSig] IntPtr M13_CreateWicBitmapRenderTarget();
    [PreserveSig] IntPtr M14_CreateHwndRenderTarget();
    [PreserveSig] IntPtr M15_CreateDxgiSurfaceRenderTarget();
    [PreserveSig] IntPtr M16_CreateDCRenderTarget();
    // ID2D1Factory1: slot 17
    [PreserveSig] int M17_CreateDevice(IDXGIDevice dxgiDevice, out ID2D1Device d2dDevice);
}

[ComImport, Guid("47dd575d-ac05-4cdd-8049-9b02cd16f44c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ID2D1Device
{
    // ID2D1Resource: slot 3
    [PreserveSig] IntPtr M03_GetFactory();
    // ID2D1Device: slot 4
    [PreserveSig] int M04_CreateDeviceContext(int options, out ID2D1DeviceContext ctx);
}

[ComImport, Guid("a898a84c-3873-4588-b08b-ebbf978df041"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ID2D1Bitmap1 { }

// ID2D1DeviceContext flattened: ID2D1Resource (1 slot: 3) + ID2D1RenderTarget
// (53 slots: 4..56) + ID2D1DeviceContext's own methods (slots 57..74).
[ComImport, Guid("e8f7fe7a-191c-466d-ad95-975678bda998"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ID2D1DeviceContext
{
    // ---- ID2D1Resource (slot 3) ----
    [PreserveSig] IntPtr M03_GetFactory();
    // ---- ID2D1RenderTarget (slots 4..56) ----
    [PreserveSig] IntPtr M04_CreateBitmap();
    [PreserveSig] IntPtr M05_CreateBitmapFromWicBitmap();
    [PreserveSig] IntPtr M06_CreateSharedBitmap();
    [PreserveSig] IntPtr M07_CreateBitmapBrush();
    [PreserveSig] IntPtr M08_CreateSolidColorBrush();
    [PreserveSig] IntPtr M09_CreateGradientStopCollection();
    [PreserveSig] IntPtr M10_CreateLinearGradientBrush();
    [PreserveSig] IntPtr M11_CreateRadialGradientBrush();
    [PreserveSig] IntPtr M12_CreateCompatibleRenderTarget();
    [PreserveSig] IntPtr M13_CreateLayer();
    [PreserveSig] IntPtr M14_CreateMesh();
    [PreserveSig] IntPtr M15_DrawLine();
    [PreserveSig] IntPtr M16_DrawRectangle();
    [PreserveSig] IntPtr M17_FillRectangle();
    [PreserveSig] IntPtr M18_DrawRoundedRectangle();
    [PreserveSig] IntPtr M19_FillRoundedRectangle();
    [PreserveSig] IntPtr M20_DrawEllipse();
    [PreserveSig] IntPtr M21_FillEllipse();
    [PreserveSig] IntPtr M22_DrawGeometry();
    [PreserveSig] IntPtr M23_FillGeometry();
    [PreserveSig] IntPtr M24_FillMesh();
    [PreserveSig] IntPtr M25_FillOpacityMask();
    // slot 26: DrawBitmap(bitmap, destRect*, opacity, interpolationMode, srcRect*)
    [PreserveSig] void M26_DrawBitmap(ID2D1Bitmap1 bitmap, ref D2D1_RECT_F destRect,
        float opacity, int interpolationMode, IntPtr srcRect);
    [PreserveSig] IntPtr M27_DrawText();
    [PreserveSig] IntPtr M28_DrawTextLayout();
    [PreserveSig] IntPtr M29_DrawGlyphRun();
    [PreserveSig] IntPtr M30_SetTransform();
    [PreserveSig] IntPtr M31_GetTransform();
    [PreserveSig] IntPtr M32_SetAntialiasMode();
    [PreserveSig] IntPtr M33_GetAntialiasMode();
    [PreserveSig] IntPtr M34_SetTextAntialiasMode();
    [PreserveSig] IntPtr M35_GetTextAntialiasMode();
    [PreserveSig] IntPtr M36_SetTextRenderingParams();
    [PreserveSig] IntPtr M37_GetTextRenderingParams();
    [PreserveSig] IntPtr M38_SetTags();
    [PreserveSig] IntPtr M39_GetTags();
    [PreserveSig] IntPtr M40_PushLayer();
    [PreserveSig] IntPtr M41_PopLayer();
    [PreserveSig] IntPtr M42_Flush();
    [PreserveSig] IntPtr M43_SaveDrawingState();
    [PreserveSig] IntPtr M44_RestoreDrawingState();
    [PreserveSig] IntPtr M45_PushAxisAlignedClip();
    [PreserveSig] IntPtr M46_PopAxisAlignedClip();
    [PreserveSig] void M47_Clear(ref D2D1_COLOR_F clearColor);
    [PreserveSig] void M48_BeginDraw();
    [PreserveSig] int M49_EndDraw(out long tag1, out long tag2);
    [PreserveSig] IntPtr M50_GetPixelFormat();
    [PreserveSig] void M51_SetDpi(float dpiX, float dpiY);
    [PreserveSig] IntPtr M52_GetDpi();
    [PreserveSig] IntPtr M53_GetSize();
    [PreserveSig] IntPtr M54_GetPixelSize();
    [PreserveSig] IntPtr M55_GetMaximumBitmapSize();
    [PreserveSig] IntPtr M56_IsSupported();
    // ---- ID2D1DeviceContext's own methods (slots 57..74) ----
    // slot 57: CreateBitmap(size, srcData, pitch, bitmapProperties*, bitmap**)
    [PreserveSig] int M57_CreateBitmap(D2D1_SIZE_U size, IntPtr sourceData, uint pitch,
        ref D2D1_BITMAP_PROPERTIES1 bitmapProperties, out ID2D1Bitmap1 bitmap);
    [PreserveSig] IntPtr M58_CreateBitmapFromWicBitmap();
    [PreserveSig] IntPtr M59_CreateColorContext();
    [PreserveSig] IntPtr M60_CreateColorContextFromFilename();
    [PreserveSig] IntPtr M61_CreateColorContextFromWicColorContext();
    // slot 62: CreateBitmapFromDxgiSurface(surface, bitmapProperties*, bitmap**)
    [PreserveSig] int M62_CreateBitmapFromDxgiSurface(IntPtr dxgiSurface, ref D2D1_BITMAP_PROPERTIES1 props,
        out ID2D1Bitmap1 bitmap);
    [PreserveSig] IntPtr M63_CreateEffect();
    [PreserveSig] IntPtr M64_CreateGradientStopCollection();
    [PreserveSig] IntPtr M65_CreateImageBrush();
    [PreserveSig] IntPtr M66_CreateBitmapBrush();
    [PreserveSig] IntPtr M67_CreateCommandList();
    [PreserveSig] IntPtr M68_IsDxgiFormatSupported();
    [PreserveSig] IntPtr M69_IsBufferPrecisionSupported();
    [PreserveSig] IntPtr M70_GetImageLocalBounds();
    [PreserveSig] IntPtr M71_GetImageWorldBounds();
    [PreserveSig] IntPtr M72_GetGlyphRunWorldBounds();
    [PreserveSig] void M73_GetDevice(out IntPtr device);
    [PreserveSig] void M74_SetTarget(ID2D1Bitmap1 image);
}

// IDCompositionDevice: slots 3..26 (Commit=3 .. CreateEffectGroup=23 .. CheckDeviceState=26)
[ComImport, Guid("c37ea93a-e7aa-450d-b16f-9746cb0407f3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDCompositionDevice
{
    [PreserveSig] int M03_Commit();
    [PreserveSig] int M04_WaitForCommitCompletion();
    [PreserveSig] int M05_GetFrameStatistics();
    [PreserveSig] int M06_CreateTargetForHwnd(IntPtr hwnd, int topmost, out IDCompositionTarget target);
    [PreserveSig] int M07_CreateVisual(out IDCompositionVisual visual);
    [PreserveSig] IntPtr M08_CreateSurface();
    [PreserveSig] IntPtr M09_CreateVirtualSurface();
    [PreserveSig] IntPtr M10_CreateSurfaceFromHandle();
    [PreserveSig] IntPtr M11_CreateSurfaceFromHwnd();
    [PreserveSig] IntPtr M12_CreateTranslateTransform();
    [PreserveSig] IntPtr M13_CreateScaleTransform();
    [PreserveSig] IntPtr M14_CreateRotateTransform();
    [PreserveSig] IntPtr M15_CreateSkewTransform();
    [PreserveSig] IntPtr M16_CreateMatrixTransform();
    [PreserveSig] IntPtr M17_CreateTransformGroup();
    [PreserveSig] IntPtr M18_CreateTranslateTransform3D();
    [PreserveSig] IntPtr M19_CreateScaleTransform3D();
    [PreserveSig] IntPtr M20_CreateRotateTransform3D();
    [PreserveSig] IntPtr M21_CreateMatrixTransform3D();
    [PreserveSig] IntPtr M22_CreateTransform3DGroup();
    [PreserveSig] int M23_CreateEffectGroup(out IDCompositionEffectGroup effectGroup);
    [PreserveSig] IntPtr M24_CreateRectangleClip();
    [PreserveSig] IntPtr M25_CreateAnimation();
    [PreserveSig] int M26_CheckDeviceState(out int isValid);
}

[ComImport, Guid("eacdd04c-117e-4e17-88f4-d1b12b0e3d89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDCompositionTarget
{
    [PreserveSig] int M03_SetRoot(IDCompositionVisual visual);
}

// IDCompositionVisual: slots 3..23 (SetEffect=10, SetClip=13/14, SetContent=15)
[ComImport, Guid("4d93059d-097b-4651-9a60-f0f25116e2f3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDCompositionVisual
{
    [PreserveSig] IntPtr M03_SetOffsetX();
    [PreserveSig] IntPtr M04_SetOffsetX();
    [PreserveSig] IntPtr M05_SetOffsetY();
    [PreserveSig] IntPtr M06_SetOffsetY();
    [PreserveSig] IntPtr M07_SetTransform();
    [PreserveSig] IntPtr M08_SetTransform();
    [PreserveSig] IntPtr M09_SetTransformParent();
    [PreserveSig] int M10_SetEffect(IDCompositionEffectGroup effect);
    [PreserveSig] IntPtr M11_SetBitmapInterpolationMode();
    [PreserveSig] IntPtr M12_SetBorderMode();
    [PreserveSig] IntPtr M13_SetClip();
    [PreserveSig] IntPtr M14_SetClip();
    [PreserveSig] int M15_SetContent([MarshalAs(UnmanagedType.IUnknown)] object content);
}

// IDCompositionEffectGroup : IDCompositionEffect : IUnknown.
// Binary order verified by runtime test on this machine's dcomp.dll: slot 3 is
// SetOpacity(IDCompositionAnimation*) and slot 4 is SetOpacity(float). (The
// Windows SDK 10.0.16299 header text / Wine IDL list the float overload first;
// calling slot 3 with a float dies with AccessViolationException, while slot 4
// returns S_OK and applies the opacity.) We only use the float setter.
[ComImport, Guid("a7929a74-e6b2-4bd6-8b95-4040119ca34d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDCompositionEffectGroup
{
    [PreserveSig] int M03_SetOpacityAnimation(IntPtr animation);
    [PreserveSig] int M04_SetOpacity(float opacity);
    [PreserveSig] int M05_SetTransform3D(IntPtr transform3D);
}

// ===========================================================================
// Win32 / D2D / DXGI plain structs and delegates (top-level so the COM
// interface signatures above can reference them). None of these names exist
// at global scope in DibOverlay.cs (its structs are nested in the class).
// ===========================================================================
[StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
[StructLayout(LayoutKind.Sequential)] public struct MSG
{
    public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt;
}
public delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct WNDCLASSEX
{
    public uint cbSize, style;
    public WndProcDelegate lpfnWndProc;
    public int cbClsExtra, cbWndExtra;
    public IntPtr hInstance, hIcon, hCursor, hbrBackground;
    public string lpszMenuName, lpszClassName;
    public IntPtr hIconSm;
}
[StructLayout(LayoutKind.Sequential)] public struct D2D1_COLOR_F { public float r, g, b, a; }
[StructLayout(LayoutKind.Sequential)] public struct D2D1_PIXEL_FORMAT { public int format, alphaMode; }
[StructLayout(LayoutKind.Sequential)] public struct D2D1_RECT_F { public float left, top, right, bottom; }
[StructLayout(LayoutKind.Sequential)] public struct D2D1_SIZE_U { public uint width, height; }
[StructLayout(LayoutKind.Sequential)] public struct D2D1_BITMAP_PROPERTIES1
{
    public D2D1_PIXEL_FORMAT pixelFormat;
    public float dpiX, dpiY;
    public int bitmapOptions;
    public IntPtr colorContext;
}
[StructLayout(LayoutKind.Sequential)]
public struct DXGI_SWAP_CHAIN_DESC1
{
    public uint Width, Height;
    public int Format;
    public int Stereo;
    public uint SampleDescCount, SampleDescQuality;
    public uint BufferUsage;
    public uint BufferCount;
    public int Scaling;
    public int SwapEffect;
    public int AlphaMode;
    public uint Flags;
}
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct DXGI_ADAPTER_DESC
{
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    public uint VendorId, DeviceId, SubSysId, Revision;
    public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
    public long AdapterLuid;
}
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct DXGI_ADAPTER_DESC1
{
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    public uint VendorId, DeviceId, SubSysId, Revision;
    public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
    public long AdapterLuid;
    public uint Flags;
}

// ===========================================================================
public class GpuOverlay
{
    // ---------------- Win32 interop ----------------
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern ushort RegisterClassEx(ref WNDCLASSEX c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style,
        int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW", CharSet = CharSet.Unicode)]
    static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", EntryPoint = "GetMessageW")] static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")] static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("user32.dll")] static extern bool PostQuitMessage(int code);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern IntPtr SetTimer(IntPtr h, IntPtr id, uint ms, IntPtr proc);
    [DllImport("user32.dll")] static extern bool KillTimer(IntPtr h, IntPtr id);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int idx);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT pt);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)] static extern IntPtr GetWindowLongPtr(IntPtr h, int idx);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetLayeredWindowAttributes(IntPtr h, uint crKey, byte bAlpha, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibrary(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)] static extern IntPtr GetProcAddress(IntPtr module, string procName);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    [DllImport("d3d11.dll", ExactSpelling = true)]
    static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags,
        [In, MarshalAs(UnmanagedType.LPArray)] int[] featureLevels, uint featureLevelCount, uint sdkVersion,
        out ID3D11Device device, out int featureLevel, out IntPtr context);
    [DllImport("dxgi.dll", ExactSpelling = true)]
    static extern int CreateDXGIFactory1(ref Guid riid, out IDXGIFactory1 factory);
    [DllImport("d2d1.dll", ExactSpelling = true)]
    static extern int D2D1CreateFactory(int factoryType, ref Guid riid, ref int factoryOptions, out ID2D1Factory1 factory);
    [DllImport("dcomp.dll", ExactSpelling = true)]
    static extern int DCompositionCreateDevice(IDXGIDevice dxgiDevice, ref Guid iid, out IDCompositionDevice device);
    [DllImport("ole32.dll", ExactSpelling = true)]
    static extern int CoInitializeEx(IntPtr reserved, uint coInit);
    [DllImport("ole32.dll", ExactSpelling = true)]
    static extern void CoUninitialize();

    // ---------------- IIDs ----------------
    static readonly Guid IID_IDXGISurface = new Guid("cafcb56c-6ac3-4889-bf47-9e23bbd260ec");
    static readonly Guid IID_IDXGIFactory2 = new Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
    static readonly Guid IID_ID2D1Factory1 = new Guid("bb12d362-daee-4b9a-aa1d-14ba401cfa1f");
    static readonly Guid IID_IDCompositionDevice = new Guid("c37ea93a-e7aa-450d-b16f-9746cb0407f3");
    static readonly Guid IID_IDXGIFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
    static readonly Guid IID_IDXGIAdapter1 = new Guid("29038f61-3839-4626-91fd-086879011a05");
    const uint DXGI_ADAPTER_FLAG_SOFTWARE = 0x2;
    const int DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE = 2;   // xGPU > dGPU > iGPU
    const int DXGI_GPU_PREFERENCE_MINIMUM_POWER = 1;      // iGPU > dGPU > xGPU

    // ---------------- constants ----------------
    const uint WS_POPUP = 0x80000000, WS_VISIBLE = 0x10000000;
    const uint WS_EX_TRANSPARENT = 0x00000020, WS_EX_TOPMOST = 0x00000008, WS_EX_TOOLWINDOW = 0x00000080;
    const uint WS_EX_NOACTIVATE = 0x08000000, WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
    // WS_EX_LAYERED + WS_EX_TRANSPARENT is the pair the system honours for
    // cross-process click-through; TRANSPARENT alone (or HTTRANSPARENT) only
    // falls through same-thread windows. DComp allows a layered target window
    // (CreateTargetForHwnd) and a composition swapchain is not bound to the
    // HWND, so the flip-model restriction does not apply here.
    const uint WS_EX_LAYERED = 0x00080000;
    const uint LWA_ALPHA = 0x00000002;
    const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010;
    static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
    const uint WM_DESTROY = 0x0002, WM_CLOSE = 0x0010, WM_ERASEBKGND = 0x0014, WM_NCHITTEST = 0x0084;
    const uint WM_TIMER = 0x0113, WM_HOTKEY = 0x0312;
    const int D2DERR_RECREATE_TARGET = unchecked((int)0x8899000C);
    const int DXGI_ERROR_DEVICE_REMOVED = unchecked((int)0x887A0005);
    const int DXGI_ERROR_DEVICE_RESET = unchecked((int)0x887A0006);
    const int DXGI_STATUS_OCCLUDED = unchecked((int)0x087A0001);
    const uint SWAPCHAIN_BUFFERS = 3;   // flip-model Present(1,0) needs >2 to stay free of queue back-pressure

    const int HALF_LANES = 12;       // half region target lane count, same as DibOverlay
    const int Pad = 8;               // shadow blur margin inside a tile, same as DibOverlay

    // exit codes (10 is reserved for initialization failure)
    const int EXIT_OK = 0;
    const int EXIT_INIT_FAILED = 10;
    const int EXIT_ENDDRAW = 2;
    const int EXIT_PRESENT = 3;
    const int EXIT_COMMIT = 4;

    // ---------------- config / hot-reloaded fields ----------------
    int fontSize, maxItems, margin, winW, winH, laneH, laneCount;
    double speed, opacity;
    int laneGap = 48;                // same initial value as DibOverlay; PollCfg updates it
    string region, feedPath, statsPath, cfgPath;
    string adapterMode = "auto";     // "auto" | "discrete" | "integrated" (startup arg; fixed at init)
    bool explicitAdapter;            // true while trying the requested adapter; false after fallback to auto
    bool autoFallbackTried;          // fallback to auto already happened once (prevents recursion)
    string adapterName = "";         // DXGI description of the adapter actually used (stats/UI)
    string driverUsed = "";          // "HARDWARE" | "WARP"
    string queuePolicy = "queue";    // same initial value as DibOverlay; PollCfg updates it
    bool demo, wantStats;
    int demoInterval;

    // ---------------- window / thread state ----------------
    IntPtr hwnd;
    static WndProcDelegate keptProc;   // keep a reference so the delegate is never collected
    volatile bool running = true;
    Thread renderThread;
    ThreadPriority renderPriority = ThreadPriority.BelowNormal;   // O5: default lower than normal (see ResolveRenderPriority)
    int presentNum = 1, presentDen = 1;                            // O11: present cadence presentNum/presentDen of refresh (full 1/1, half 1/2, m/n)
    string presentMode = "full";                                   // O11: normalized mode string "full" | "half" | "m/n" (logs only)
    int presentSkipAccum;                                          // O11: Bresenham accumulator for skipped vblanks (render thread only)
    volatile int exitCode = EXIT_OK;
    static bool verbose;

    // ---------------- danmaku state (touched by the render thread only) ----------------
    class Item {
        public ID2D1Bitmap1 Bmp;
        public int W, H;
        public double X;
        public int Y, Lane;
        public bool Dead;      // removed from items, tile released
        public bool Pending;   // waiting for the background tile producer
    }
    class FeedMsg { public string T; }
    readonly List<Item> items = new List<Item>();
    readonly List<FeedMsg> queue = new List<FeedMsg>();
    readonly object queueLock = new object();
    Item[] laneLast;
    Random rand = new Random();
    int dropQueue, dropOld;
    int dropFull;                    // bubbles dropped because all lanes were busy under queuePolicy=drop
    long feedPos;
    bool feedPrimed;
    int tileFailLogs;

    // pacing / stats counters (render thread only)
    // pacedFrames / pacedTotal count render cadence ticks: one per presented
    // frame while active (Present(1,0) already aligned the frame to vblank),
    // one per idle compositor/timer tick while nothing is on screen.
    long pacedFrames, pacedTotal;
    double statsWindowStartMs, logWindowStartMs, lastFramePeriodMs;
    double lastPollMs, lastAdmitMs, lastStatsMs, lastDemoMs, lastTickMs, lastCfgMs;

    // ---------------- text tiles (O8: cache + background producer) ----------------
    Font font;                       // render thread: MeasureString (and sync fallback raster)

    // Render-thread measurement scratch (lazy): one reusable 1x1 Bitmap +
    // Graphics + StringFormat instead of allocating them for every bubble.
    Bitmap measureBmp;
    Graphics measureG;
    StringFormat measureSf;
    bool measureReady;

    // LRU tile cache (render thread only): key = text + "|" + fontSize ->
    // finished premultiplied compact BGRA tile.
    const int TileCacheMaxEntries = 400;
    const long TileCacheMaxBytes = 16L * 1024 * 1024;
    class TileCacheEntry { public string Key; public byte[] Pix; public int W, H; }
    readonly Dictionary<string, LinkedListNode<TileCacheEntry>> tileCache = new Dictionary<string, LinkedListNode<TileCacheEntry>>();
    readonly LinkedList<TileCacheEntry> tileCacheLru = new LinkedList<TileCacheEntry>();
    long tileCacheBytes;
    long tileHits, tileMiss;         // render thread, cumulative
    int tilePending;                 // render thread: items still waiting for a tile

    // Background tile producer. The render thread queues jobs and drains
    // results; the producer only touches its own Font and the shared queues.
    class TileJob { public string Key; public string Shown; public int W, H; }
    class TileResult { public string Key; public string Shown; public int W, H; public byte[] Pix; public bool Ok; public string Err; public double Ms; }
    // One in-flight job per key; every item waiting for that key joins it (render thread only).
    class TileWait { public string Key; public string Shown; public int W, H; public List<Item> Items = new List<Item>(); }
    readonly Dictionary<string, TileWait> tileWaiters = new Dictionary<string, TileWait>();
    readonly object tileLock = new object();
    readonly Queue<TileJob> tileReq = new Queue<TileJob>();       // render -> producer
    readonly Queue<TileResult> tileDone = new Queue<TileResult>(); // producer -> render
    AutoResetEvent tileReqEvent;
    Thread tileThread;
    volatile bool tileStop;
    volatile bool tileProducerAlive; // false -> render thread rasterizes synchronously
    bool tilesAsync;                 // producer started at init (log: tiles=async+lru)

    // render-thread tile timing accumulators for the 2s verbose tick line
    double tileMsAccum, measMsAccum;
    long tileMsCount, measMsCount;

    // ---------------- idle pacing (compositor clock) ----------------
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate uint WaitForCompositorClockProc(uint count, IntPtr handles, uint timeoutMs);
    WaitForCompositorClockProc clockWait;
    bool clockModeOk;
    int clockFailStreak;
    long clockFailTotal;
    bool lastFrameVsyncPaced;        // true when the last successful Present blocked on vblank (not occluded)

    // ---------------- GPU objects (created and released on the render thread) ----------------
    ID3D11Device d3dDevice;
    IntPtr d3dContext;
    IDXGIDevice dxgiDevice;
    IDXGIAdapter adapter;
    IDXGIFactory2 factory2;
    IDXGISwapChain1 swapChain;
    IntPtr backbufferSurface;
    ID2D1Factory1 d2dFactory;
    ID2D1Device d2dDevice;
    ID2D1DeviceContext d2dCtx;
    ID2D1Bitmap1 d2dTarget;
    IDCompositionDevice dcomp;
    IDCompositionTarget dcompTarget;
    IDCompositionVisual dcompVisual;
    IDCompositionEffectGroup dcompEffect;
    bool effectOpacityOk;            // true: root visual effect group carries whole-layer opacity
    float appliedAlpha;              // QuantizedAlpha(opacity), updated on init and by PollCfg
    string lastBad = "";

    // Same 8 demo words as DibOverlay.MakeDemo (ASCII source, \uXXXX escapes).
    static readonly string[] demoWords = new string[] {
        "\u8FD9\u6CE2\u64CD\u4F5C\u53EF\u4EE5",
        "\u4E3B\u64AD\u4ECA\u5929\u72B6\u6001\u4E0D\u9519",
        "\u94BB\u77F3\u70B9\u70B9\u70B9",
        "\u8FD9\u4E2A\u5730\u56FE\u6211\u719F",
        "\u4E0B\u73ED\u4E86\u660E\u5929\u89C1",
        "666",
        "\u521A\u6765\uFF0C\u8BB2\u5230\u54EA\u4E86",
        "\u8FD9\u4E2A\u8D5B\u5B63\u5200\u76AE\u5341\u8FDE\u53D1"
    };

    // ---------------- logging ----------------
    static void LogAlways(string tag, string msg)
    {
        try {
            Console.WriteLine("[gpu] " + tag + ": " + msg);
            Console.Out.Flush();
        } catch { }
    }

    static void VLog(string tag, string msg)
    {
        if (!verbose) return;
        try {
            Console.WriteLine("[gpu] " + tag + ": " + msg);
            Console.Out.Flush();
        } catch { }
    }

    static string Hex(int hr) { return "0x" + hr.ToString("X8"); }

    // (byte)(opacity * 255) truncation, then float / 255: same byte as DibOverlay's
    // BLENDFUNCTION.SourceConstantAlpha = (byte)max(0, min(255, (int)(opacity*255))).
    static float QuantizedAlpha(double op)
    {
        int b = (int)(op * 255.0);
        if (b < 0) b = 0;
        if (b > 255) b = 255;
        return b / 255.0f;
    }

    static void Rel(object o)
    {
        if (o == null) return;
        try { Marshal.ReleaseComObject(o); } catch { }
    }

    // =============== entry ===============
    // Signature identical to DibOverlay.Run plus the optional trailing
    // adapter preference ("auto" | "discrete" | "integrated"). Returns the
    // process exit code.
    public static int Run(int fontSize, double speed, int maxItems, double opacity, int margin,
                          string region, bool demo, int demoInterval, bool wantStats,
                          string feedPath, string statsPath, string cfgPath)
    {
        return Run(fontSize, speed, maxItems, opacity, margin, region, demo, demoInterval, wantStats,
            feedPath, statsPath, cfgPath, "auto");
    }

    public static int Run(int fontSize, double speed, int maxItems, double opacity, int margin,
                          string region, bool demo, int demoInterval, bool wantStats,
                          string feedPath, string statsPath, string cfgPath, string adapterMode)
    {
        GpuOverlay o = new GpuOverlay();
        o.fontSize = fontSize; o.speed = speed; o.maxItems = maxItems;
        o.opacity = opacity; o.margin = margin; o.region = region;
        o.demo = demo; o.demoInterval = demoInterval; o.wantStats = wantStats;
        o.feedPath = feedPath; o.statsPath = statsPath; o.cfgPath = cfgPath;
        o.adapterMode = NormalizeAdapterMode(adapterMode);
        return o.RunCore();
    }

    static string NormalizeAdapterMode(string m)
    {
        if (m == "discrete" || m == "integrated") return m;
        return "auto";
    }

    // O5: render thread priority. Default BelowNormal so Lossless Scaling and the
    // browser get CPU first when the machine is busy; A/B switch via env
    // DANMAKU_GPU_PRIORITY = below (default) | normal | above.
    static ThreadPriority ResolveRenderPriority()
    {
        string p = (Environment.GetEnvironmentVariable("DANMAKU_GPU_PRIORITY") ?? "").Trim().ToLowerInvariant();
        if (p == "normal") return ThreadPriority.Normal;
        if (p == "above" || p == "abovenormal") return ThreadPriority.AboveNormal;
        return ThreadPriority.BelowNormal;
    }

    // O11: frame present cadence presentNum/presentDen of the display refresh.
    // DANMAKU_GPU_PRESENT: "" / "full" -> 1/1 (full rate, default, unchanged);
    // "half" -> 1/2 (legacy alias, same as O11); "m/n" -> m/n with integers
    // 1 <= m < n <= 16 (trimmed, lowercase; e.g. "3/5"); anything else or a
    // parse failure -> 1/1 (full), never fails. Delete the variable to revert.
    static void ResolvePresentMode(out int num, out int den, out string mode)
    {
        num = 1; den = 1; mode = "full";
        string p = (Environment.GetEnvironmentVariable("DANMAKU_GPU_PRESENT") ?? "").Trim().ToLowerInvariant();
        if (p.Length == 0 || p == "full") return;
        if (p == "half") { num = 1; den = 2; mode = "half"; return; }
        int slash = p.IndexOf('/');
        if (slash <= 0 || slash != p.LastIndexOf('/')) return;
        string a = p.Substring(0, slash).Trim();
        string b = p.Substring(slash + 1).Trim();
        if (a.Length == 0 || b.Length == 0) return;
        int n1, n2;
        if (!int.TryParse(a, NumberStyles.None, CultureInfo.InvariantCulture, out n1)) return;
        if (!int.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out n2)) return;
        if (n1 < 1 || n1 >= n2 || n2 > 16) return;
        num = n1; den = n2;
        mode = n1.ToString(CultureInfo.InvariantCulture) + "/" + n2.ToString(CultureInfo.InvariantCulture);
    }

    int RunCore()
    {
        verbose = Environment.GetEnvironmentVariable("DANMAKU_GPU_DEBUG") == "1";

        EnableDpiAwareness();   // must happen before GetSystemMetrics so sizes are physical pixels
        // O5: no timeBeginPeriod(1) here. It raised this process's timer resolution
        // globally just for the idle 90fps timer fallback; the active path is paced
        // by Present(1, 0) and idle by the compositor clock, so the fallback tolerates
        // the default ~15.6ms Sleep granularity.

        winW = GetSystemMetrics(0);
        int scrH = GetSystemMetrics(1);
        winH = scrH;
        if (region == "half") winH = (int)(scrH * 0.5);
        else if (region == "quarter") winH = (int)(scrH * 0.25);

        // Lanes: identical formulas to DibOverlay.RunCore.
        int autoLaneH = (int)Math.Ceiling(fontSize * 1.55);
        if (region == "half") {
            int fitH = Math.Max(1, (winH - margin) / HALF_LANES);
            laneH = Math.Max(autoLaneH, fitH);
            laneCount = Math.Max(1, Math.Min(HALF_LANES, (winH - margin) / laneH));
        } else {
            laneH = autoLaneH;
            laneCount = Math.Max(1, (winH - margin) / laneH);
        }
        laneLast = new Item[laneCount];

        // Config hot-reload fields start from the same values as DibOverlay and
        // only change on the first PollCfg (~500ms after start).
        laneGap = 48;
        queuePolicy = "queue";
        appliedAlpha = QuantizedAlpha(opacity);

        try {
            font = new Font("Microsoft YaHei", fontSize, FontStyle.Regular, GraphicsUnit.Pixel);
        } catch (Exception ex) {
            LogAlways("init", "FAIL font creation: " + ex.GetType().Name + ": " + ex.Message);
            return EXIT_INIT_FAILED;
        }

        try {
            CreateWindow();
        } catch (Exception ex) {
            LogAlways("init", "FAIL window creation: " + ex.Message);
            CleanupWindow();
            try { if (font != null) font.Dispose(); } catch { }
            return EXIT_INIT_FAILED;
        }

        VLog("cfg", string.Format(CultureInfo.InvariantCulture,
            "screen={0}x{1} region={2} winH={3} margin={4} fontSize={5} laneH={6} lanes={7} speed={8} opacity={9} alpha={10:0.0000} maxItems={11} demo={12} demoInterval={13} stats={14}",
            winW, scrH, region, winH, margin, fontSize, laneH, laneCount, speed, opacity, appliedAlpha,
            maxItems, demo, demoInterval, wantStats));
        if (verbose) LogWindowChecks();

        SetTimer(hwnd, new IntPtr(2), 2000, IntPtr.Zero);        // re-pin topmost every 2s
        bool hk = RegisterHotKey(hwnd, 1, 0x0001 | 0x0002, 0x44); // Ctrl+Alt+D; failure is not fatal
        VLog("input", "RegisterHotKey(Ctrl+Alt+D)=" + hk);

        running = true;
        renderThread = new Thread(RenderThreadProc);
        renderThread.IsBackground = true;
        renderPriority = ResolveRenderPriority();
        renderThread.Priority = renderPriority;
        ResolvePresentMode(out presentNum, out presentDen, out presentMode);
        VLog("init", "present=" + presentMode);
        try {
            renderThread.Start();
        } catch (Exception ex) {
            LogAlways("init", "FAIL render thread start: " + ex.GetType().Name + ": " + ex.Message);
            CleanupWindow();
            try { if (font != null) font.Dispose(); } catch { }
            return EXIT_INIT_FAILED;
        }

        if (wantStats) {
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "win=0,0 {0}x{1}  lanes={2}  renderer=gpu", winW, winH, laneCount));
        }

        MessageLoop();

        running = false;
        if (renderThread != null && !renderThread.Join(5000))
            LogAlways("warn", "render thread did not exit within 5000ms");

        CleanupWindow();
        try { if (font != null) font.Dispose(); } catch { }

        int code = exitCode;
        VLog("done", string.Format(CultureInfo.InvariantCulture,
            "exitCode={0} pacedTotal={1}", code, pacedTotal));
        return code;
    }

    static void EnableDpiAwareness()
    {
        bool ok = false;
        int err = 0;
        try {
            ok = SetProcessDpiAwarenessContext(new IntPtr(-4));   // PER_MONITOR_AWARE_V2
            if (!ok) err = Marshal.GetLastWin32Error();
        } catch (Exception ex) {
            VLog("dpi", "SetProcessDpiAwarenessContext exception: " + ex.Message);
        }
        if (ok) {
            VLog("dpi", "SetProcessDpiAwarenessContext(-4) ok");
            return;
        }
        bool ok2 = false;
        try { ok2 = SetProcessDPIAware(); } catch { }
        VLog("dpi", "SetProcessDpiAwarenessContext(-4) failed err=" + err + "; SetProcessDPIAware=" + ok2);
    }

    // =============== window ===============
    void CreateWindow()
    {
        IntPtr inst = GetModuleHandle(null);
        string cls = "DanmakuGpuOverlay";
        keptProc = WndProc;
        WNDCLASSEX wc = new WNDCLASSEX();
        wc.cbSize = (uint)Marshal.SizeOf(typeof(WNDCLASSEX));
        wc.style = 0;
        wc.lpfnWndProc = keptProc;
        wc.hInstance = inst;
        wc.lpszClassName = cls;
        ushort atom = RegisterClassEx(ref wc);
        if (atom == 0) throw new Exception("RegisterClassEx failed err=" + Marshal.GetLastWin32Error());

        uint ex = WS_EX_NOREDIRECTIONBITMAP | WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT;
        hwnd = CreateWindowEx(ex, cls, "danmaku-gpu", WS_POPUP | WS_VISIBLE, 0, 0, winW, winH,
            IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) throw new Exception("CreateWindowEx failed err=" + Marshal.GetLastWin32Error());
        // A layered window is not composed until its attributes are set once.
        // bAlpha=255 changes nothing visually: DComp still owns the pixels and
        // the real opacity is applied by the effect group / per-tile DrawBitmap.
        if (!SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA)) {
            throw new Exception("SetLayeredWindowAttributes failed err=" + Marshal.GetLastWin32Error());
        }
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
    }

    void LogWindowChecks()
    {
        long st = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        VLog("window", string.Format(CultureInfo.InvariantCulture,
            "hwnd=0x{0:X} style=0x{1:X8} exstyle=0x{2:X8}", hwnd.ToInt64(), st, ex));
        VLog("window", string.Format(CultureInfo.InvariantCulture,
            "style POPUP={0} VISIBLE={1} | ex NOREDIRECTIONBITMAP={2} TOPMOST={3} TOOLWINDOW={4} NOACTIVATE={5} TRANSPARENT={6} LAYERED={7} (LAYERED+TRANSPARENT required for cross-process click-through)",
            (st & 0x80000000L) != 0, (st & 0x10000000L) != 0, (ex & 0x00200000L) != 0, (ex & 0x8L) != 0,
            (ex & 0x80L) != 0, (ex & 0x08000000L) != 0, (ex & 0x20L) != 0, (ex & 0x00080000L) != 0));
        IntPtr fg = GetForegroundWindow();
        VLog("window", string.Format(CultureInfo.InvariantCulture, "IsWindowVisible={0} foregroundIsSelf={1} foregroundHwnd=0x{2:X}",
            IsWindowVisible(hwnd), fg == hwnd, fg.ToInt64()));

        int cx = winW / 2, cy = winH / 2;
        IntPtr lparam = (IntPtr)((cy << 16) | (cx & 0xFFFF));
        IntPtr ht = SendMessage(hwnd, WM_NCHITTEST, IntPtr.Zero, lparam);
        VLog("hittest", string.Format(CultureInfo.InvariantCulture, "SendMessage(WM_NCHITTEST,{0},{1}) -> {2} (HTTRANSPARENT=-1: {3}; same-thread only, not a click-through proof)",
            cx, cy, ht.ToInt64(), ht.ToInt64() == -1));
        // NOTE: same-thread WindowFromPoint is NOT a cross-process proof (HTTRANSPARENT
        // falls through same-thread windows). Kept for logging only; the real
        // check is the foreign-process hitprobe in tools/gpu-probe/run-gpu-probe.ps1.
        POINT pt; pt.X = cx; pt.Y = cy;
        IntPtr wfp = WindowFromPoint(pt);
        VLog("hittest", string.Format(CultureInfo.InvariantCulture, "WindowFromPoint({0},{1}) -> hwnd=0x{2:X} isSelf={3} (same-thread, informational)",
            cx, cy, wfp.ToInt64(), wfp == hwnd));
    }

    IntPtr WndProc(IntPtr h, uint msg, IntPtr wp, IntPtr lp)
    {
        if (msg == WM_NCHITTEST) return new IntPtr(-1);   // HTTRANSPARENT: click-through
        if (msg == WM_ERASEBKGND) return new IntPtr(1);
        if (msg == WM_HOTKEY) { PostQuitMessage(0); return IntPtr.Zero; }
        if (msg == WM_TIMER) {
            if (wp.ToInt64() == 2) SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
            return IntPtr.Zero;
        }
        if (msg == WM_CLOSE) { DestroyWindow(h); return IntPtr.Zero; }
        if (msg == WM_DESTROY) { PostQuitMessage(0); return IntPtr.Zero; }
        return DefWindowProc(h, msg, wp, lp);
    }

    void MessageLoop()
    {
        MSG m;
        int r;
        while ((r = GetMessage(out m, IntPtr.Zero, 0, 0)) > 0) {
            TranslateMessage(ref m);
            DispatchMessage(ref m);
        }
        if (r < 0) LogAlways("warn", "GetMessage returned " + r);
    }

    void CleanupWindow()
    {
        try { if (hwnd != IntPtr.Zero) UnregisterHotKey(hwnd, 1); } catch { }
        try { if (hwnd != IntPtr.Zero) KillTimer(hwnd, new IntPtr(2)); } catch { }
        try { if (hwnd != IntPtr.Zero) DestroyWindow(hwnd); } catch { }
        hwnd = IntPtr.Zero;
    }

    // =============== render thread ===============
    void RenderThreadProc()
    {
        int coHr = CoInitializeEx(IntPtr.Zero, 0);   // MTA
        bool gpuOk = false;
        try {
            if (!InitGpu()) {
                // 10 = GPU initialization failure: Program.cs prints the error and
                // exits with this code; there is no fallback renderer anymore.
                exitCode = EXIT_INIT_FAILED;
                LogAlways("init", "GPU initialization failed; exiting with code " + EXIT_INIT_FAILED + " (no fallback renderer)");
                PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                return;
            }
            gpuOk = true;
            RenderLoop();
        } catch (Exception ex) {
            LogAlways("fatal", "render thread exception: " + ex.GetType().Name + ": " + ex.Message);
            if (exitCode == 0) exitCode = gpuOk ? EXIT_PRESENT : EXIT_INIT_FAILED;
            try { PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero); } catch { }
        } finally {
            try { CleanupGpu(); } catch (Exception ex) { VLog("cleanup", "error: " + ex.Message); }
            if (coHr >= 0) CoUninitialize();
        }
    }

    // Returns false on any initialization failure; never throws.
    bool InitGpu()
    {
        // Self-test hook (probe only): force the initialization-failure path
        // (exit code 10, window exits) without real GPU trouble.
        if (Environment.GetEnvironmentVariable("DANMAKU_GPU_SELFTEST_INITFAIL") == "1") {
            LogAlways("init", "FAIL self-test hook DANMAKU_GPU_SELFTEST_INITFAIL=1");
            return false;
        }
        try {
            return InitGpuCore();
        } catch (Exception ex) {
            LogAlways("init", "FAIL exception during GPU init: " + ex.GetType().Name + ": " + ex.Message);
            return false;
        }
    }

    // Enumerate the hardware adapters once (software adapters such as the
    // Microsoft Basic Render Driver are skipped). Order depends on `pref`:
    //   0  -> no GPU preference (plain DXGI enumeration)
    //   1  -> minimum power  (iGPU first)
    //   2  -> high performance (dGPU/xGPU first)
    // Returns the number of entries written to `list` (up to max).
    int EnumerateHardwareAdapters(int pref, IntPtr[] list, string[] names, int max)
    {
        int n = 0;
        IDXGIFactory1 f1 = null;
        IDXGIFactory6 f6 = null;
        try {
            Guid iid1 = IID_IDXGIFactory1;
            int hr = CreateDXGIFactory1(ref iid1, out f1);
            if (hr < 0 || f1 == null) {
                VLog("adapter", "CreateDXGIFactory1 failed hr=" + Hex(hr));
                return 0;
            }
            if (pref != 0) {
                try { f6 = (IDXGIFactory6)f1; } catch { f6 = null; }
            }
            for (int i = 0; i < 16 && n < max; i++) {
                IDXGIAdapter1 a = null;
                hr = -1;
                if (f6 != null) {
                    Guid iidA = IID_IDXGIAdapter1;
                    hr = f6.M29_EnumAdapterByGpuPreference(i, pref, ref iidA, out a);
                } else {
                    // Plain enumeration; on systems without IDXGIFactory6 the
                    // first non-software adapter is the default (usually iGPU).
                    hr = f1.M12_EnumAdapters1(i, out a);
                }
                if (hr < 0 || a == null) break;
                DXGI_ADAPTER_DESC1 d;
                int dhr = a.M10_GetDesc1(out d);
                string desc = (dhr >= 0 && d.Description != null) ? d.Description.Trim('\0') : "";
                bool sw = dhr >= 0 && (d.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0;
                VLog("adapter", string.Format(CultureInfo.InvariantCulture,
                    "candidate[{0}] name={1} vendor=0x{2:X4} device=0x{3:X4} dedicated={4}MB shared={5}MB software={6}",
                    i, desc, dhr >= 0 ? d.VendorId : 0, dhr >= 0 ? d.DeviceId : 0,
                    dhr >= 0 ? (ulong)d.DedicatedVideoMemory / 1048576UL : 0,
                    dhr >= 0 ? (ulong)d.SharedSystemMemory / 1048576UL : 0, sw));
                if (!sw) {
                    list[n] = Marshal.GetIUnknownForObject(a);
                    names[n] = desc;
                    n++;
                }
                try { Marshal.ReleaseComObject(a); } catch { }
            }
        } catch (Exception ex) {
            VLog("adapter", "enumeration error: " + ex.GetType().Name + ": " + ex.Message);
        } finally {
            // f6 is a QI cast of the same RCW as f1; releasing f1 releases both.
            if (f1 != null) { try { Marshal.ReleaseComObject(f1); } catch { } }
        }
        return n;
    }

    // Create the D3D11 device on a specific adapter (pAdapter != NULL requires
    // D3D_DRIVER_TYPE_UNKNOWN). Returns the HRESULT; the immediate context is
    // stored in d3dContext on success.
    int CreateDeviceOnAdapter(IntPtr adapterPtr, int[] levels, out int fl)
    {
        fl = 0;
        IntPtr ctx = IntPtr.Zero;
        int hr = D3D11CreateDevice(adapterPtr, 0 /*UNKNOWN*/, IntPtr.Zero, 0x20, levels, (uint)levels.Length, 7,
            out d3dDevice, out fl, out ctx);
        if (hr >= 0) d3dContext = ctx;
        else if (ctx != IntPtr.Zero) { try { Marshal.Release(ctx); } catch { } }
        return hr;
    }

    // Choose the adapter for the requested preference. Returns the adapter
    // IUnknown pointer (0 = let the system pick the default adapter) and the
    // plain array index it came from. On "discrete"/"integrated" the wanted
    // class is picked when present; otherwise falls back to the default.
    IntPtr PickAdapter(out int pickedIndex, out string pickedName)
    {
        pickedIndex = -1;
        pickedName = "";
        if (!explicitAdapter) return IntPtr.Zero;

        int pref = adapterMode == "discrete" ? DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE : DXGI_GPU_PREFERENCE_MINIMUM_POWER;
        IntPtr[] list = new IntPtr[16];
        string[] names = new string[16];
        int n = EnumerateHardwareAdapters(pref, list, names, 16);
        if (n <= 0) {
            LogAlways("adapter", "no hardware adapter enumerated (" + adapterMode + "); falling back to system default");
            explicitAdapter = false;
            return IntPtr.Zero;
        }
        if (n == 1) {
            LogAlways("adapter", "only one hardware adapter (" + names[0] + "); " + adapterMode + " request is a no-op");
        }
        pickedIndex = 0;
        pickedName = names[0];
        IntPtr result = list[0];
        for (int i = 1; i < n; i++) {
            if (list[i] != IntPtr.Zero) { try { Marshal.Release(list[i]); } catch { } }
        }
        LogAlways("adapter", "mode=" + adapterMode + " -> picked " + pickedName);
        return result;
    }

    // A step after device creation failed on the requested adapter: retry the
    // whole init once with the system default adapter (auto). Never recurses
    // more than once because explicitAdapter is cleared first.
    bool FallbackOrFail(string step, int hr)
    {
        if (driverUsed == "HARDWARE" && explicitAdapter && !autoFallbackTried) {
            LogAlways("adapter", step + " failed on " + adapterName + " hr=" + Hex(hr) + "; falling back to system default adapter");
            autoFallbackTried = true;
            explicitAdapter = false;
            CleanupGpu();
            adapterName = "";
            return InitGpuCore();
        }
        LogAlways("init", "FAIL " + step + " hr=" + Hex(hr));
        return false;
    }

    bool InitGpuCore()
    {
        int hr = -1;
        int[] levels = new int[] { 0xb000, 0xa100, 0xa000 };
        int fl = 0;
        IntPtr chosen = IntPtr.Zero;
        int pickedIndex = -1;
        string pickedName = "";
        explicitAdapter = adapterMode != "auto" && !autoFallbackTried;
        try {
            chosen = PickAdapter(out pickedIndex, out pickedName);
        } catch (Exception ex) {
            LogAlways("adapter", "PickAdapter threw " + ex.GetType().Name + ": " + ex.Message + "; using system default");
            explicitAdapter = false;
            chosen = IntPtr.Zero;
        }

        if (chosen != IntPtr.Zero) {
            VLog("init", "D3D11CreateDevice (explicit adapter: " + pickedName + ", DRIVER_TYPE_UNKNOWN, BGRA_SUPPORT, FL 11.0/10.1/10.0) ...");
            hr = CreateDeviceOnAdapter(chosen, levels, out fl);
            try { Marshal.Release(chosen); } catch { }
            chosen = IntPtr.Zero;
            // Self-test hook (probe only): force the explicit-adapter path to
            // fail so the fallback-to-auto branch can be exercised without
            // real driver trouble.
            if (hr >= 0 && Environment.GetEnvironmentVariable("DANMAKU_GPU_SELFTEST_ADAPTERFAIL") == "1") {
                LogAlways("adapter", "self-test hook DANMAKU_GPU_SELFTEST_ADAPTERFAIL=1: treating explicit adapter " + pickedName + " as failed");
                CleanupGpu();
                hr = unchecked((int)0x8007000E);   // E_OUTOFMEMORY, any failure HRESULT
            }
            if (hr < 0) {
                LogAlways("adapter", "explicit adapter " + pickedName + " failed hr=" + Hex(hr) + "; falling back to system default");
                explicitAdapter = false;
                adapterName = "";
                pickedName = "";
            } else {
                adapterName = pickedName;
                driverUsed = "HARDWARE";
            }
        }
        if (adapterName == "") {
            VLog("init", "D3D11CreateDevice (HARDWARE, BGRA_SUPPORT, FL 11.0/10.1/10.0) ...");
            hr = D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, levels, (uint)levels.Length, 7,
                out d3dDevice, out fl, out d3dContext);
            driverUsed = "HARDWARE";
            if (hr < 0) {
                LogAlways("init", "D3D11 HARDWARE failed hr=" + Hex(hr) + ", trying WARP");
                hr = D3D11CreateDevice(IntPtr.Zero, 5, IntPtr.Zero, 0x20, levels, (uint)levels.Length, 7,
                    out d3dDevice, out fl, out d3dContext);
                driverUsed = "WARP";
                adapterName = "Microsoft Basic Render Driver (WARP)";
            }
        }
        if (hr < 0 || d3dDevice == null) { LogAlways("init", "FAIL D3D11CreateDevice hr=" + Hex(hr)); return false; }
        VLog("init", "D3D11CreateDevice OK driver=" + driverUsed + " featureLevel=0x" + fl.ToString("X4"));

        dxgiDevice = (IDXGIDevice)d3dDevice;
        hr = dxgiDevice.M07_GetAdapter(out adapter);
        if (hr < 0 || adapter == null) { LogAlways("init", "FAIL IDXGIDevice.GetAdapter hr=" + Hex(hr)); return false; }
        try {
            DXGI_ADAPTER_DESC desc;
            if (adapter.M08_GetDesc(out desc) >= 0 && desc.Description != null) {
                if (driverUsed != "WARP") adapterName = desc.Description.Trim('\0');
                VLog("init", "adapter=" + desc.Description.Trim('\0') + " vendor=0x" + desc.VendorId.ToString("X4") + " device=0x" + desc.DeviceId.ToString("X4") +
                    " mode=" + adapterMode + " explicit=" + explicitAdapter + " requestedIndex=" + pickedIndex);
            }
        } catch (Exception ex) { VLog("init", "adapter desc skipped: " + ex.Message); }
        if (adapterName == "") adapterName = "default adapter";

        Guid iidFactory2 = IID_IDXGIFactory2;
        hr = adapter.M06_GetParent(ref iidFactory2, out factory2);
        if (hr < 0 || factory2 == null) return FallbackOrFail("IDXGIAdapter.GetParent(Factory2)", hr);

        DXGI_SWAP_CHAIN_DESC1 sd = new DXGI_SWAP_CHAIN_DESC1();
        sd.Width = (uint)winW; sd.Height = (uint)winH;
        sd.Format = 87;            // DXGI_FORMAT_B8G8R8A8_UNORM
        sd.Stereo = 0;
        sd.SampleDescCount = 1; sd.SampleDescQuality = 0;
        sd.BufferUsage = 0x20;     // DXGI_USAGE_RENDER_TARGET_OUTPUT
        sd.BufferCount = SWAPCHAIN_BUFFERS;
        sd.Scaling = 0;            // DXGI_SCALING_STRETCH
        sd.SwapEffect = 3;         // DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL
        sd.AlphaMode = 1;          // DXGI_ALPHA_MODE_PREMULTIPLIED
        sd.Flags = 0;
        hr = factory2.M24_CreateSwapChainForComposition(d3dDevice, ref sd, IntPtr.Zero, out swapChain);
        if (hr < 0 || swapChain == null) return FallbackOrFail("CreateSwapChainForComposition", hr);
        VLog("init", "swapchain OK (B8G8R8A8_UNORM, PREMULTIPLIED, FLIP_SEQUENTIAL, buffers=" + SWAPCHAIN_BUFFERS + ") " + winW + "x" + winH);

        Guid iidSurface = IID_IDXGISurface;
        hr = swapChain.M09_GetBuffer(0, ref iidSurface, out backbufferSurface);
        if (hr < 0 || backbufferSurface == IntPtr.Zero) return FallbackOrFail("IDXGISwapChain.GetBuffer", hr);

        int opt = 0;
        Guid iidFactory1 = IID_ID2D1Factory1;
        hr = D2D1CreateFactory(0, ref iidFactory1, ref opt, out d2dFactory);
        if (hr < 0 || d2dFactory == null) { LogAlways("init", "FAIL D2D1CreateFactory(Factory1) hr=" + Hex(hr)); return false; }
        hr = d2dFactory.M17_CreateDevice(dxgiDevice, out d2dDevice);
        if (hr < 0 || d2dDevice == null) return FallbackOrFail("ID2D1Factory1.CreateDevice", hr);
        hr = d2dDevice.M04_CreateDeviceContext(0, out d2dCtx);
        if (hr < 0 || d2dCtx == null) { LogAlways("init", "FAIL ID2D1Device.CreateDeviceContext hr=" + Hex(hr)); return false; }
        VLog("init", "D2D factory/device/context OK");

        D2D1_BITMAP_PROPERTIES1 bp = new D2D1_BITMAP_PROPERTIES1();
        bp.pixelFormat.format = 87;     // B8G8R8A8_UNORM
        bp.pixelFormat.alphaMode = 1;   // PREMULTIPLIED
        bp.dpiX = 96f; bp.dpiY = 96f;
        bp.bitmapOptions = 3;           // TARGET | CANNOT_DRAW: composition backbuffer has no SRV bind flag
        bp.colorContext = IntPtr.Zero;
        hr = d2dCtx.M62_CreateBitmapFromDxgiSurface(backbufferSurface, ref bp, out d2dTarget);
        if (hr < 0 || d2dTarget == null) return FallbackOrFail("CreateBitmapFromDxgiSurface", hr);
        d2dCtx.M74_SetTarget(d2dTarget);
        d2dCtx.M51_SetDpi(96f, 96f);
        VLog("init", "D2D bitmap target OK (from swapchain backbuffer)");

        Guid iidDComp = IID_IDCompositionDevice;
        hr = DCompositionCreateDevice(dxgiDevice, ref iidDComp, out dcomp);
        if (hr < 0 || dcomp == null) return FallbackOrFail("DCompositionCreateDevice", hr);
        hr = dcomp.M06_CreateTargetForHwnd(hwnd, 1, out dcompTarget);
        if (hr < 0 || dcompTarget == null) return FallbackOrFail("IDCompositionDevice.CreateTargetForHwnd", hr);
        hr = dcomp.M07_CreateVisual(out dcompVisual);
        if (hr < 0 || dcompVisual == null) { LogAlways("init", "FAIL IDCompositionDevice.CreateVisual hr=" + Hex(hr)); return false; }
        hr = dcompVisual.M15_SetContent(swapChain);
        if (hr < 0) { LogAlways("init", "FAIL IDCompositionVisual.SetContent hr=" + Hex(hr)); return false; }

        // Whole-layer opacity via an effect group on the root visual. Optional:
        // if anything here fails we degrade to DrawBitmap(opacity = alpha) per tile.
        effectOpacityOk = false;
        try {
            IDCompositionEffectGroup eg = null;
            int ehr = dcomp.M23_CreateEffectGroup(out eg);
            if (ehr >= 0 && eg != null) {
                int ohr = eg.M04_SetOpacity(appliedAlpha);
                int shr = (ohr >= 0) ? dcompVisual.M10_SetEffect(eg) : ohr;
                if (shr >= 0) {
                    dcompEffect = eg;
                    effectOpacityOk = true;
                    VLog("init", "layer opacity via effect group SetOpacity(" + appliedAlpha.ToString("0.0000", CultureInfo.InvariantCulture) + ")");
                } else {
                    VLog("init", "effect group unavailable (hr=" + Hex(shr) + "); using per-tile DrawBitmap opacity " + appliedAlpha.ToString("0.0000", CultureInfo.InvariantCulture));
                    Rel(eg);
                }
            } else {
                VLog("init", "CreateEffectGroup failed hr=" + Hex(ehr) + "; using per-tile DrawBitmap opacity " + appliedAlpha.ToString("0.0000", CultureInfo.InvariantCulture));
            }
        } catch (Exception ex) {
            VLog("init", "effect group threw " + ex.GetType().Name + ": " + ex.Message + "; using per-tile DrawBitmap opacity");
        }
        if (!effectOpacityOk) {
            LogAlways("init", "layer effect-group opacity unavailable; applying quantized opacity per tile instead (alpha=" +
                appliedAlpha.ToString("0.0000", CultureInfo.InvariantCulture) + ")");
        }

        hr = dcompTarget.M03_SetRoot(dcompVisual);
        if (hr < 0) return FallbackOrFail("IDCompositionTarget.SetRoot", hr);
        hr = dcomp.M03_Commit();
        if (hr < 0) return FallbackOrFail("IDCompositionDevice.Commit", hr);
        VLog("init", "DirectComposition OK (device/target/visual(root, content=swapchain), committed)");

        tilesAsync = StartTileProducer();
        ResolveClockWait();
        LogAlways("init", "GPU init complete (driver=" + driverUsed + " adapter=" + adapterName + " mode=" + EffectiveAdapterMode() + " requested=" + adapterMode +
            " paced=" + PacingMode() + " prio=" + renderPriority + " opacity=" + (effectOpacityOk ? "effect-group" : "per-tile") + " lanes=" + laneCount +
            " tiles=" + (tilesAsync ? "async+lru" : "sync") + " present=" + presentMode + ")");
        return true;
    }

    // Active frames: Present(1, 0) vblank wait on the swapchain. Idle frames:
    // compositor clock wait (or the 90fps timer fallback when unavailable).
    string PacingMode()
    {
        return "present-vsync/idle-" + ((clockModeOk && clockWait != null) ? "compositor-clock" : "timer-90fps");
    }

    // Resolve DCompositionWaitForCompositorClock (dcomp.dll, Windows 11 22000+).
    // Used for idle pacing only: active frames are paced by Present(1, 0).
    // Missing export -> idle falls back to the 90fps timer wait.
    void ResolveClockWait()
    {
        clockModeOk = false;
        clockWait = null;
        clockFailStreak = 0;
        clockFailTotal = 0;
        // Self-test hook (probe only): exercise the 90fps timer fallback path.
        if (Environment.GetEnvironmentVariable("DANMAKU_GPU_SELFTEST_PACE") == "timer") {
            VLog("pace", "self-test hook DANMAKU_GPU_SELFTEST_PACE=timer: idle pacing uses 90fps timer");
            return;
        }
        try {
            IntPtr mod = GetModuleHandle("dcomp.dll");
            if (mod == IntPtr.Zero) mod = LoadLibrary("dcomp.dll");
            if (mod == IntPtr.Zero) {
                VLog("pace", "dcomp.dll module handle unavailable; idle pacing falls back to 90fps timer");
                return;
            }
            IntPtr p = GetProcAddress(mod, "DCompositionWaitForCompositorClock");
            if (p == IntPtr.Zero) {
                VLog("pace", "DCompositionWaitForCompositorClock not exported; idle pacing falls back to 90fps timer");
                return;
            }
            clockWait = (WaitForCompositorClockProc)Marshal.GetDelegateForFunctionPointer(p, typeof(WaitForCompositorClockProc));
            clockModeOk = true;
            VLog("pace", "compositor clock wait resolved; idle pacing follows the compositor clock");
        } catch (Exception ex) {
            clockWait = null;
            clockModeOk = false;
            VLog("pace", "compositor clock wait unavailable (" + ex.GetType().Name + ": " + ex.Message + "); idle pacing falls back to 90fps timer");
        }
    }

    // =============== render loop (render thread) ===============
    void RenderLoop()
    {
        Stopwatch sw = Stopwatch.StartNew();
        lastTickMs = 0; lastPollMs = 0; lastAdmitMs = 0; lastStatsMs = 0; lastDemoMs = 0; lastCfgMs = 0;
        statsWindowStartMs = 0; logWindowStartMs = 0; lastFramePeriodMs = 0;
        pacedFrames = 0; pacedTotal = 0; lastFrameVsyncPaced = false;
        presentSkipAccum = 0;
        long lastLogPaced = 0;
        long framesPresented = 0;
        bool needClear = true;      // first frame (or after the last bubble left) clears and presents once
        long slowFrames = 0;
        double drawAccum = 0; long drawCount = 0;
        lock (queueLock) queue.Clear();
        items.Clear();

        while (running) {
            double frameStart = sw.Elapsed.TotalMilliseconds;
            double now = frameStart;
            double dt = now - lastTickMs;
            bool presented = false;
            bool vsyncPaced = false;
            if (dt >= 0.5) {
                lastTickMs = now;
                try {
                    Tick(now, dt);
                } catch (Exception ex) {
                    LogAlways("fatal", "tick exception: " + ex.GetType().Name + ": " + ex.Message);
                    if (exitCode == 0) exitCode = EXIT_PRESENT;
                    try { PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero); } catch { }
                    break;
                }

                bool hasItems = items.Count > 0;
                lastFrameVsyncPaced = false;
                if (hasItems) {
                    double t0 = sw.Elapsed.TotalMilliseconds;
                    int res = DrawFrame(false);
                    drawAccum += sw.Elapsed.TotalMilliseconds - t0; drawCount++;
                    if (res != 0) { FailRender(res); break; }
                    framesPresented++;
                    presented = true; vsyncPaced = lastFrameVsyncPaced;
                    needClear = true;
                } else if (needClear) {
                    // Transition non-empty -> empty (or first frame): clear + present once.
                    int res = DrawFrame(true);
                    if (res != 0) { FailRender(res); break; }
                    framesPresented++;
                    presented = true; vsyncPaced = lastFrameVsyncPaced;
                    needClear = false;
                }
                // else: idle with nothing to show -> no redraw, no Present, no Commit.

                // O11: slow-frame threshold scales with the share of vblanks each
                // submitted frame occupies (presentDen/presentNum). Anchored on a
                // 60Hz frame (16.7ms) x 1.5 = 25ms per occupied vblank, floor 34ms:
                // full -> max(34, 25) = 34; half -> max(34, 50) = 50; 3/5 -> 41.67.
                double slowThresholdMs = Math.Max(34.0, 25.0 * presentDen / (double)presentNum);
                if (dt > slowThresholdMs) slowFrames++;
            }

            // Active frames were already paced by Present(1, 0) (it blocked until
            // the compositor took the frame on a vblank boundary). Everything
            // else - idle loop, sub-0.5ms spin, occluded Present - waits for the
            // next compositor clock tick (or the 90fps timer fallback).
            if (presented && vsyncPaced) {
                pacedFrames++; pacedTotal++;
                lastFramePeriodMs = sw.Elapsed.TotalMilliseconds - frameStart;
                if (presentDen > presentNum) {
                    // O11: skip vblanks before the next frame is drawn/presented so
                    // one frame is submitted every presentDen/presentNum vblanks.
                    // Measured: in this mode Present(1,0) returns immediately (frame
                    // only queued) and the first compositor tick is the vblank that
                    // displays the frame just submitted; each further tick skips one
                    // more vblank. So calls = 1 display tick + skips. Skips are spread
                    // evenly (Bresenham): every presentNum frames skip
                    // (presentDen - presentNum) vblanks in total, e.g. half (1/2)
                    // skips 1 every frame, 3/5 skips 0,1,1,0,1,1..., 2/3 alternates
                    // 0,1, 1/4 skips 3 every frame. Full (1/1) never enters here.
                    presentSkipAccum += presentDen - presentNum;
                    int skips = presentSkipAccum / presentNum;
                    presentSkipAccum %= presentNum;
                    WaitNextVblank();
                    for (int i = 0; i < skips; i++) WaitNextVblank();
                    lastFramePeriodMs = sw.Elapsed.TotalMilliseconds - frameStart;   // full presentDen/presentNum-vblank period
                }
            } else {
                Pace(sw, frameStart);
            }

            if (verbose && now - logWindowStartMs >= 2000.0) {
                double span = Math.Max(1.0, now - logWindowStartMs);
                double vfps = (pacedTotal - lastLogPaced) * 1000.0 / span;
                double tileMsAvg = tileMsCount > 0 ? tileMsAccum / tileMsCount : 0.0;
                double measMsAvg = measMsCount > 0 ? measMsAccum / measMsCount : 0.0;
                VLog("tick", string.Format(CultureInfo.InvariantCulture,
                    "t={0:0.0}s pacedFps={1:0.0} pacedTotal={2} presentedTotal={3} onscreen={4} queued={5} drawMsAvg={6:0.00} slowFrames={7} mode={8} frameMs={9:0.0} opacity={10:0.0000} policy={11} laneGap={12} needClear={13} clockFail={14} tileHits={15} tileMiss={16} tilePending={17} tileMsAvg={18:0.00} measMsAvg={19:0.00} tileCache={20}",
                    now / 1000.0, vfps, pacedTotal, framesPresented, items.Count, QueueCount(),
                    drawCount > 0 ? drawAccum / drawCount : 0.0, slowFrames, PacingMode(), lastFramePeriodMs,
                    appliedAlpha, queuePolicy, laneGap, needClear, clockFailTotal,
                    tileHits, tileMiss, tilePending, tileMsAvg, measMsAvg, tileCache.Count));
                logWindowStartMs = now;
                lastLogPaced = pacedTotal;
                drawAccum = 0; drawCount = 0;
                tileMsAccum = 0; tileMsCount = 0; measMsAccum = 0; measMsCount = 0;
            }
        }

        double elapsedMs = Math.Max(1.0, sw.Elapsed.TotalMilliseconds);
        VLog("stats", string.Format(CultureInfo.InvariantCulture,
            "render loop end: pacedTotal={0} presentedTotal={1} elapsed={2:0.00}s avgPacedFps={3:0.0} slowFrames={4} remainingItems={5} exitCode={6} clockFailTotal={7} tileHits={8} tileMiss={9} tilePending={10} tileCache={11}",
            pacedTotal, framesPresented, elapsedMs / 1000.0, pacedTotal * 1000.0 / elapsedMs, slowFrames, items.Count, exitCode, clockFailTotal,
            tileHits, tileMiss, tilePending, tileCache.Count));
    }

    // O11: pure wait for one compositor clock tick, used only between active
    // frames in reduced-rate modes (presentDen > presentNum: half, m/n). Called
    // 1 + skips times per frame: 1 display tick + skips skipped vblanks. It
    // never touches the cadence counters (pacedFrames/pacedTotal/
    // lastFramePeriodMs are updated by the caller) nor the idle fallback state
    // (clockModeOk/clockFailStreak/clockFailTotal stay owned by Pace). Missing
    // export, idle fallback already active, throw or non-zero status -> plain
    // Thread.Sleep(8).
    void WaitNextVblank()
    {
        if (clockModeOk && clockWait != null) {
            try {
                uint ret = clockWait(0, IntPtr.Zero, 100);   // count=0, handles=NULL, timeout 100ms
                if (ret == 0) return;
            } catch { }
        }
        Thread.Sleep(8);
    }

    // Idle pacing: wait for the next compositor clock tick; any persistent
    // failure (or a missing export) falls back to a ~90fps timer wait like
    // DibOverlay. Active frames never come here: Present(1, 0) paces them.
    // O5: without timeBeginPeriod(1) the fallback Sleep() may round up to the
    // default ~15.6ms tick (~64Hz idle). Idle only polls feed/config, harmless.
    void Pace(Stopwatch sw, double frameStartMs)
    {
        if (clockModeOk && clockWait != null) {
            uint ret = 0;
            bool threw = false;
            try {
                ret = clockWait(0, IntPtr.Zero, 100);   // count=0, handles=NULL, timeout 100ms
            } catch (Exception ex) {
                threw = true;
                clockModeOk = false;
                LogAlways("pace", "compositor clock wait threw " + ex.GetType().Name + ": " + ex.Message +
                    "; idle pacing falls back to 90fps timer wait");
            }
            if (!threw) {
                if (ret == 0) {
                    clockFailStreak = 0;
                    pacedFrames++; pacedTotal++;
                    lastFramePeriodMs = sw.Elapsed.TotalMilliseconds - frameStartMs;
                    return;
                }
                clockFailStreak++;
                clockFailTotal++;
                if (clockFailStreak < 8) {
                    // brief compositor hiccup (e.g. occluded): pause a little and retry next loop
                    Thread.Sleep(8);
                    pacedFrames++; pacedTotal++;
                    lastFramePeriodMs = sw.Elapsed.TotalMilliseconds - frameStartMs;
                    return;
                }
                clockModeOk = false;
                LogAlways("pace", "compositor clock wait failed 8 times in a row (last status=0x" + ret.ToString("X8") +
                    "); idle pacing falls back to 90fps timer wait");
            }
        }
        double used = sw.Elapsed.TotalMilliseconds - frameStartMs;
        int wait = (int)Math.Round(1000.0 / 90.0 - used);
        if (wait > 0) Thread.Sleep(wait);
        pacedFrames++; pacedTotal++;
        lastFramePeriodMs = sw.Elapsed.TotalMilliseconds - frameStartMs;
    }

    int QueueCount()
    {
        lock (queueLock) return queue.Count;
    }

    // =============== tick (same order and periods as DibOverlay.Tick) ===============
    void Tick(double nowMs, double dt)
    {
        DrainTiles();   // O8: non-blocking pickup of finished background tiles
        if (nowMs - lastPollMs >= 120) {
            lastPollMs = nowMs;
            if (demo) MakeDemo(nowMs); else PollFeed();
        }
        if (nowMs - lastAdmitMs >= 70) { lastAdmitMs = nowMs; AdmitAll(); }
        if (nowMs - lastCfgMs >= 500) { lastCfgMs = nowMs; PollCfg(); }
        if (nowMs - lastStatsMs >= 3000) { lastStatsMs = nowMs; WriteStats(nowMs); }
        Move(dt);
    }

    void Move(double dt)
    {
        double shift = speed * dt / 1000.0;
        for (int i = items.Count - 1; i >= 0; i--) {
            Item it = items[i];
            it.X -= shift;
            if (it.X + it.W < 0) {
                if (laneLast[it.Lane] == it) laneLast[it.Lane] = null;
                items.RemoveAt(i);
                ReleaseTile(it);
            }
        }
    }

    // At most 6 admitted per call, at most 120 attempts. Same policy semantics as DibOverlay.
    void AdmitAll()
    {
        int n = 0, tries = 0;
        while (n < 6 && tries < 120) {
            tries++;
            FeedMsg msg = null;
            lock (queueLock) {
                if (queue.Count > 0) { msg = queue[0]; queue.RemoveAt(0); }
            }
            if (msg == null) break;
            if (!AddBubble(msg.T)) {
                if (queuePolicy == "drop") {
                    dropFull++;
                    continue;
                }
                lock (queueLock) queue.Insert(0, msg);   // queue mode: strict head-of-line blocking
                break;
            }
            n++;
        }
    }

    int FreeLane()
    {
        var empty = new List<int>();
        var ready = new List<int>();
        for (int i = 0; i < laneCount; i++) {
            Item last = laneLast[i];
            if (last == null) empty.Add(i);
            else if (last.X + last.W + laneGap <= winW) ready.Add(i);   // tile width includes Pad; laneGap measured at tile edge
        }
        if (empty.Count > 0) return empty[rand.Next(empty.Count)];
        if (ready.Count > 0) return ready[rand.Next(ready.Count)];
        return -1;
    }

    bool AddBubble(string text)
    {
        if (string.IsNullOrEmpty(text)) return true;

        // Ask for a lane before rasterizing: no tile work when every lane is busy.
        int lane = FreeLane();
        if (lane < 0) return false;

        string key = text + "|" + fontSize.ToString(CultureInfo.InvariantCulture);

        // 1) LRU cache hit (render thread only, no GDI+): upload the stored tile.
        byte[] cpix; int cw, ch;
        if (TileCacheGet(key, out cpix, out cw, out ch)) {
            tileHits++;
            ID2D1Bitmap1 cbmp = CreateTileBitmap(cpix, cw, ch);
            if (cbmp == null) { TileFailLog(cw, ch); return true; }
            AddItem(NewItem(cbmp, cw, ch, lane), lane);
            return true;
        }
        tileMiss++;

        // 2) No producer: old synchronous path (measure + raster on this thread).
        if (!tileProducerAlive) {
            byte[] pix; int w, h, st;
            MakeTile(text, out pix, out w, out h, out st);
            TileCachePut(key, pix, w, h);
            ID2D1Bitmap1 bmp = CreateTileBitmap(pix, w, h);
            if (bmp == null) { TileFailLog(w, h); return true; }
            AddItem(NewItem(bmp, w, h, lane), lane);
            return true;
        }

        // 3) Async: cheap measure/truncate here, rasterize on the producer thread.
        long m0 = Stopwatch.GetTimestamp();
        string shown; int mw, mh;
        MeasureTile(text, out shown, out mw, out mh);
        measMsAccum += (double)(Stopwatch.GetTimestamp() - m0) * 1000.0 / (double)Stopwatch.Frequency;
        measMsCount++;

        Item it = NewItem(null, mw, mh, lane);
        it.Pending = true; tilePending++;
        AddItem(it, lane);

        TileWait wait;
        if (tileWaiters.TryGetValue(key, out wait)) {
            wait.Items.Add(it);          // same key already queued/in flight: join that job
            return true;
        }
        wait = new TileWait();
        wait.Key = key; wait.Shown = shown; wait.W = mw; wait.H = mh;
        wait.Items.Add(it);
        tileWaiters[key] = wait;
        TileJob job = new TileJob();
        job.Key = key; job.Shown = shown; job.W = mw; job.H = mh;
        lock (tileLock) { tileReq.Enqueue(job); }
        try { if (tileReqEvent != null) tileReqEvent.Set(); } catch { }
        return true;
    }

    Item NewItem(ID2D1Bitmap1 bmp, int w, int h, int lane)
    {
        Item it = new Item();
        it.Bmp = bmp; it.W = w; it.H = h;
        it.X = winW;
        it.Y = margin + lane * laneH;
        it.Lane = lane;
        return it;
    }

    void AddItem(Item it, int lane)
    {
        items.Add(it);
        laneLast[lane] = it;

        if (maxItems > 0) {
            while (items.Count > maxItems) {
                Item old = items[0];
                if (laneLast[old.Lane] == old) laneLast[old.Lane] = null;
                items.RemoveAt(0);
                ReleaseTile(old);
                dropOld++;
            }
        }
    }

    void TileFailLog(int w, int h)
    {
        if (tileFailLogs < 5) {
            tileFailLogs++;
            LogAlways("tile", "CreateBitmap failed (" + w + "x" + h + "); bubble skipped");
        }
    }

    void ReleaseTile(Item it)
    {
        if (it == null) return;
        it.Dead = true;
        if (it.Pending) { it.Pending = false; if (tilePending > 0) tilePending--; }
        if (it.Bmp != null) { Rel(it.Bmp); it.Bmp = null; }
    }

    // Uploads the premultiplied BGRA tile (compact w*4 pitch) as a D2D bitmap.
    ID2D1Bitmap1 CreateTileBitmap(byte[] pix, int w, int h)
    {
        if (d2dCtx == null || pix == null || w <= 0 || h <= 0) return null;
        D2D1_SIZE_U sz = new D2D1_SIZE_U();
        sz.width = (uint)w; sz.height = (uint)h;
        D2D1_BITMAP_PROPERTIES1 bp = new D2D1_BITMAP_PROPERTIES1();
        bp.pixelFormat.format = 87;     // B8G8R8A8_UNORM
        bp.pixelFormat.alphaMode = 1;   // PREMULTIPLIED
        bp.dpiX = 96f; bp.dpiY = 96f;
        bp.bitmapOptions = 0;           // D2D1_BITMAP_OPTIONS_NONE
        bp.colorContext = IntPtr.Zero;
        GCHandle pin = GCHandle.Alloc(pix, GCHandleType.Pinned);
        try {
            ID2D1Bitmap1 bmp = null;
            int hr = d2dCtx.M57_CreateBitmap(sz, pin.AddrOfPinnedObject(), (uint)(w * 4), ref bp, out bmp);
            if (hr < 0 || bmp == null) {
                VLog("tile", "CreateBitmap(" + w + "x" + h + ") failed hr=" + Hex(hr));
                return null;
            }
            return bmp;
        } finally {
            pin.Free();
        }
    }

    // =============== frame draw / present / commit (render thread) ===============
    void FailRender(int res)
    {
        if (exitCode == 0) exitCode = res;
        LogAlways("fatal", "frame failed code=" + res + " " + lastBad + "; closing overlay");
        try { PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero); } catch { }
    }

    // clearOnly=true: transparent clear + present + commit (idle transition / first frame).
    // Returns 0 on success, otherwise EXIT_ENDDRAW / EXIT_PRESENT / EXIT_COMMIT.
    int DrawFrame(bool clearOnly)
    {
        D2D1_COLOR_F clear = new D2D1_COLOR_F();   // premultiplied transparent black
        d2dCtx.M48_BeginDraw();
        d2dCtx.M47_Clear(ref clear);
        if (!clearOnly) {
            float tileOpacity = effectOpacityOk ? 1.0f : appliedAlpha;
            for (int i = 0; i < items.Count; i++) {
                Item it = items[i];
                if (it.Bmp == null) continue;
                int x0 = (int)Math.Round(it.X);          // same banker's rounding as DibOverlay.Compose
                if (x0 >= winW || x0 + it.W <= 0) continue;
                D2D1_RECT_F r = new D2D1_RECT_F();
                r.left = (float)x0; r.top = (float)it.Y;
                r.right = (float)(x0 + it.W); r.bottom = (float)(it.Y + it.H);
                // interpolation 0 = nearest neighbor: tiles are placed 1:1 on integer pixels
                d2dCtx.M26_DrawBitmap(it.Bmp, ref r, tileOpacity, 0, IntPtr.Zero);
            }
        }
        long tag1, tag2;
        int hr = d2dCtx.M49_EndDraw(out tag1, out tag2);
        if (hr < 0) {
            lastBad = "EndDraw hr=" + Hex(hr) + " tag1=" + tag1 + " tag2=" + tag2 +
                (hr == D2DERR_RECREATE_TARGET ? " (D2DERR_RECREATE_TARGET)" : "");
            return EXIT_ENDDRAW;
        }
        // Sync interval 1 on the 3-buffer flip-model swapchain: Present blocks
        // until the compositor takes the frame on a vblank boundary, so the
        // frame cadence IS the display refresh (no separate clock wait for
        // active frames). The old sync=0 + clock-wait pair blocked inside
        // Present for 12-57ms once DWM back-pressure built up with 2 buffers.
        int phr = swapChain.M08_Present(1, 0);
        if (phr < 0) {
            lastBad = "Present hr=" + Hex(phr) +
                ((phr == DXGI_ERROR_DEVICE_REMOVED || phr == DXGI_ERROR_DEVICE_RESET) ? " (DXGI_ERROR_DEVICE_REMOVED/RESET)" : "");
            return EXIT_PRESENT;
        }
        // DXGI_STATUS_OCCLUDED (>= 0): frame accepted but not vblank-paced;
        // the render loop paces the next iteration with the idle clock wait.
        lastFrameVsyncPaced = (phr != DXGI_STATUS_OCCLUDED);
        int chr = dcomp.M03_Commit();
        if (chr < 0) { lastBad = "DComp Commit hr=" + Hex(chr); return EXIT_COMMIT; }
        return 0;
    }

    // =============== text tile (verbatim port of DibOverlay.MakeTile/Blur) ===============
    // One tile per bubble: black text -> r=3 two-pass box blur -> white text -> premultiplied BGRA.
    // O8: split into MeasureTile (render thread, reusable Graphics) and
    // RasterizeTile (background producer; also used by the sync fallback).
    void MakeTile(string text, out byte[] pix, out int w, out int h, out int st)
    {
        string shown;
        MeasureTile(text, out shown, out w, out h);
        pix = RasterizeTile(font, shown, w, h);
        st = w * 4;
    }

    // Measure + ellipsis truncation on the render thread. Same MeasureString
    // arguments, truncation loop and w/h formulas as the old MakeTile, but the
    // 1x1 Bitmap / Graphics / StringFormat are created once and reused.
    void MeasureTile(string text, out string shown, out int w, out int h)
    {
        if (!measureReady) {
            measureBmp = new Bitmap(1, 1);
            measureG = Graphics.FromImage(measureBmp);
            measureSf = StringFormat.GenericTypographic;
            measureSf.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
            measureReady = true;
        }
        shown = text;
        SizeF sz = measureG.MeasureString(text, font, new PointF(0, 0), measureSf);

        // GDI+ has no automatic ellipsis: drop characters until it fits.
        double maxW = Math.Min(winW - 2 * margin, winW * 0.62) - Pad * 2;
        if (sz.Width > maxW) {
            for (int n = text.Length - 1; n > 0; n--) {
                string cut = text.Substring(0, n) + "\u2026";
                SizeF s2 = measureG.MeasureString(cut, font, new PointF(0, 0), measureSf);
                if (s2.Width <= maxW) { shown = cut; sz = s2; break; }
                if (n == 1) { shown = "\u2026"; sz = measureG.MeasureString(shown, font, new PointF(0, 0), measureSf); break; }
            }
        }
        w = (int)Math.Ceiling(sz.Width) + Pad * 2;
        h = Math.Max((int)Math.Ceiling(sz.Height), (int)Math.Ceiling(font.GetHeight())) + Pad * 2;
    }

    // Rasterize a measured tile. `f` must be the caller's own Font instance
    // (GDI+ objects are thread-affine); every other GDI+ object is local to
    // this call. Returns compact premultiplied BGRA (w*4*h bytes).
    static byte[] RasterizeTile(Font f, string shown, int w, int h)
    {
        byte[] pix;
        using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
        using (var g = Graphics.FromImage(bmp)) {
            g.TextRenderingHint = TextRenderingHint.AntiAlias;   // grayscale AA (no ClearType fringes on transparent background)
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using (var sf = StringFormat.GenericTypographic)
            using (var black = new SolidBrush(Color.Black))
            using (var white = new SolidBrush(Color.White)) {
                sf.FormatFlags |= StringFormatFlags.NoWrap;

                // shadow first, blur it, white text last (reverse order would blur the white text too)
                g.DrawString(shown, f, black, new PointF(Pad, Pad), sf);

                var rect = new Rectangle(0, 0, w, h);
                BitmapData bd = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
                try {
                    int n = bd.Stride * h;
                    byte[] buf = new byte[n];
                    Marshal.Copy(bd.Scan0, buf, 0, n);
                    Blur(buf, bd.Stride, w, h, 3, 2);
                    Marshal.Copy(buf, 0, bd.Scan0, n);
                } finally { bmp.UnlockBits(bd); }

                g.DrawString(shown, f, white, new PointF(Pad, Pad), sf);
            }

            // straight alpha -> premultiplied
            var rect2 = new Rectangle(0, 0, w, h);
            BitmapData bd2 = bmp.LockBits(rect2, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try {
                pix = new byte[bd2.Stride * h];
                Marshal.Copy(bd2.Scan0, pix, 0, pix.Length);
                for (int i = 0; i < pix.Length; i += 4) {
                    int a = pix[i + 3];
                    if (a == 0) { pix[i] = pix[i + 1] = pix[i + 2] = 0; continue; }
                    if (a == 255) continue;
                    pix[i]     = (byte)(pix[i]     * a / 255);
                    pix[i + 1] = (byte)(pix[i + 1] * a / 255);
                    pix[i + 2] = (byte)(pix[i + 2] * a / 255);
                }
                if (bd2.Stride != w * 4) {
                    // LockBits stride may carry row padding: repack to compact w*4
                    byte[] packed = new byte[w * 4 * h];
                    for (int y = 0; y < h; y++)
                        Buffer.BlockCopy(pix, y * bd2.Stride, packed, y * w * 4, w * 4);
                    pix = packed;
                }
            } finally { bmp.UnlockBits(bd2); }
        }
        return pix;
    }

    // =============== tile LRU cache (render thread only) ===============
    bool TileCacheGet(string key, out byte[] pix, out int w, out int h)
    {
        LinkedListNode<TileCacheEntry> node;
        if (!tileCache.TryGetValue(key, out node)) { pix = null; w = 0; h = 0; return false; }
        tileCacheLru.Remove(node);
        tileCacheLru.AddFirst(node);
        pix = node.Value.Pix; w = node.Value.W; h = node.Value.H;
        return true;
    }

    void TileCachePut(string key, byte[] pix, int w, int h)
    {
        if (pix == null || w <= 0 || h <= 0) return;
        if ((long)pix.Length > TileCacheMaxBytes) return;   // never cache a single oversized tile
        LinkedListNode<TileCacheEntry> node;
        if (tileCache.TryGetValue(key, out node)) {
            tileCacheBytes -= node.Value.Pix.Length;
            node.Value.Pix = pix; node.Value.W = w; node.Value.H = h;
            tileCacheBytes += pix.Length;
            tileCacheLru.Remove(node);
        } else {
            TileCacheEntry e = new TileCacheEntry();
            e.Key = key; e.Pix = pix; e.W = w; e.H = h;
            node = new LinkedListNode<TileCacheEntry>(e);
            tileCache[key] = node;
            tileCacheBytes += pix.Length;
        }
        tileCacheLru.AddFirst(node);
        while (tileCacheLru.Count > TileCacheMaxEntries || tileCacheBytes > TileCacheMaxBytes) {
            LinkedListNode<TileCacheEntry> last = tileCacheLru.Last;
            if (last == null) break;
            tileCacheLru.RemoveLast();
            tileCache.Remove(last.Value.Key);
            tileCacheBytes -= last.Value.Pix.Length;
            if (last == node) break;
        }
    }

    // =============== background tile producer (O8) ===============
    bool StartTileProducer()
    {
        try {
            tileStop = false;
            if (tileReqEvent == null) tileReqEvent = new AutoResetEvent(false);
            tileProducerAlive = true;
            Thread t = new Thread(TileProducerProc);
            t.IsBackground = true;
            t.Name = "danmaku-tile";
            t.Priority = ThreadPriority.BelowNormal;   // O8/O5: never outrank LS / browser threads
            tileThread = t;
            t.Start();
            return true;
        } catch (Exception ex) {
            tileProducerAlive = false;
            tileThread = null;
            LogAlways("tile", "producer thread start failed (" + ex.GetType().Name + ": " + ex.Message + "); tiles use the synchronous path");
            return false;
        }
    }

    void StopTileProducer()
    {
        tileStop = true;
        try { if (tileReqEvent != null) tileReqEvent.Set(); } catch { }
        Thread t = tileThread;
        tileThread = null;
        if (t != null) {
            try {
                if (t.IsAlive && !t.Join(500))
                    LogAlways("tile", "producer thread did not exit within 500ms; abandoning (background thread)");
            } catch { }
        }
        tileProducerAlive = false;
        lock (tileLock) { tileReq.Clear(); tileDone.Clear(); }
    }

    // Producer thread: owns its Font (GDI+ thread affinity), rasterizes one
    // job at a time with the exact same RasterizeTile as the sync path, and
    // posts the result back. Exiting clears tileProducerAlive so the render
    // thread falls back to synchronous rasterization for anything pending.
    void TileProducerProc()
    {
        Font pFont = null;
        try {
            try {
                pFont = new Font("Microsoft YaHei", fontSize, FontStyle.Regular, GraphicsUnit.Pixel);
            } catch (Exception ex) {
                LogAlways("tile", "producer font creation failed (" + ex.GetType().Name + ": " + ex.Message + "); falling back to sync tiles");
                return;
            }
            while (true) {
                TileJob job = null;
                lock (tileLock) {
                    if (tileStop) break;
                    if (tileReq.Count > 0) job = tileReq.Dequeue();
                }
                if (job == null) {
                    if (tileReqEvent != null) tileReqEvent.WaitOne(100);
                    continue;
                }
                TileResult res = new TileResult();
                res.Key = job.Key; res.Shown = job.Shown; res.W = job.W; res.H = job.H;
                long t0 = Stopwatch.GetTimestamp();
                try {
                    res.Pix = RasterizeTile(pFont, job.Shown, job.W, job.H);
                    res.Ok = res.Pix != null && res.Pix.Length == job.W * 4 * job.H;
                    if (!res.Ok) res.Err = "unexpected tile buffer size";
                } catch (Exception ex) {
                    res.Ok = false; res.Pix = null;
                    res.Err = ex.GetType().Name + ": " + ex.Message;
                }
                res.Ms = (double)(Stopwatch.GetTimestamp() - t0) * 1000.0 / (double)Stopwatch.Frequency;
                lock (tileLock) { tileDone.Enqueue(res); }
            }
        } catch (Exception ex) {
            LogAlways("tile", "producer thread exception: " + ex.GetType().Name + ": " + ex.Message);
        } finally {
            try { if (pFont != null) pFont.Dispose(); } catch { }
            lock (tileLock) { tileProducerAlive = false; }
        }
    }

    // Render thread, non-blocking: move finished tiles into the cache and
    // attach a D2D bitmap to every still-alive item waiting for that key.
    void DrainTiles()
    {
        List<TileResult> done = null;
        bool alive;
        lock (tileLock) {
            if (tileDone.Count > 0) { done = new List<TileResult>(tileDone); tileDone.Clear(); }
            alive = tileProducerAlive;
        }
        if (done != null) {
            for (int i = 0; i < done.Count; i++) {
                TileResult res = done[i];
                TileWait wait;
                if (!tileWaiters.TryGetValue(res.Key, out wait)) continue;
                tileWaiters.Remove(res.Key);
                tileMsAccum += res.Ms; tileMsCount++;
                if (res.Ok && res.Pix != null) {
                    TileCachePut(res.Key, res.Pix, res.W, res.H);
                    for (int j = 0; j < wait.Items.Count; j++) AttachTile(wait.Items[j], res.Pix, res.W, res.H);
                } else {
                    if (tileFailLogs < 5) {
                        tileFailLogs++;
                        LogAlways("tile", "producer raster failed (" + (res.Err != null ? res.Err : "unknown") + "); falling back to sync tile");
                    }
                    SyncResolveWait(wait);
                }
            }
        }
        if (!alive && tileWaiters.Count > 0) {
            // Producer died mid-run: finish every outstanding key synchronously.
            List<TileWait> all = new List<TileWait>(tileWaiters.Values);
            tileWaiters.Clear();
            lock (tileLock) { tileReq.Clear(); }
            for (int i = 0; i < all.Count; i++) SyncResolveWait(all[i]);
        }
    }

    void AttachTile(Item it, byte[] pix, int w, int h)
    {
        if (it == null) return;
        if (it.Pending) { it.Pending = false; if (tilePending > 0) tilePending--; }
        if (it.Dead || it.Bmp != null) return;
        ID2D1Bitmap1 bmp = CreateTileBitmap(pix, w, h);
        if (bmp == null) { TileFailLog(w, h); return; }
        it.Bmp = bmp;
    }

    // Synchronous fallback on the render thread (producer unavailable/failed).
    void SyncResolveWait(TileWait wait)
    {
        byte[] pix = null;
        try {
            pix = RasterizeTile(font, wait.Shown, wait.W, wait.H);
        } catch (Exception ex) {
            LogAlways("tile", "sync fallback raster failed: " + ex.GetType().Name + ": " + ex.Message);
            pix = null;
        }
        if (pix != null) TileCachePut(wait.Key, pix, wait.W, wait.H);
        for (int j = 0; j < wait.Items.Count; j++) {
            Item it = wait.Items[j];
            if (pix == null) {
                if (it.Pending) { it.Pending = false; if (tilePending > 0) tilePending--; }
                continue;
            }
            AttachTile(it, pix, wait.W, wait.H);
        }
    }

    // Separable box blur, two passes ~ gaussian. Only used on the pure black shadow layer.
    static void Blur(byte[] buf, int stride, int w, int h, int r, int passes)
    {
        byte[] tmp = new byte[buf.Length];
        for (int p = 0; p < passes; p++) {
            // horizontal
            for (int y = 0; y < h; y++) {
                int row = y * stride;
                for (int x = 0; x < w; x++) {
                    int sb = 0, sg = 0, sr2 = 0, sa = 0, cnt = 0;
                    for (int k = -r; k <= r; k++) {
                        int xx = x + k;
                        if (xx < 0 || xx >= w) continue;
                        int o = row + xx * 4;
                        sb += buf[o]; sg += buf[o + 1]; sr2 += buf[o + 2]; sa += buf[o + 3];
                        cnt++;
                    }
                    int d = row + x * 4;
                    tmp[d] = (byte)(sb / cnt); tmp[d + 1] = (byte)(sg / cnt);
                    tmp[d + 2] = (byte)(sr2 / cnt); tmp[d + 3] = (byte)(sa / cnt);
                }
            }
            // vertical
            for (int x = 0; x < w; x++) {
                for (int y = 0; y < h; y++) {
                    int sb = 0, sg = 0, sr2 = 0, sa = 0, cnt = 0;
                    for (int k = -r; k <= r; k++) {
                        int yy = y + k;
                        if (yy < 0 || yy >= h) continue;
                        int o = yy * stride + x * 4;
                        sb += tmp[o]; sg += tmp[o + 1]; sr2 += tmp[o + 2]; sa += tmp[o + 3];
                        cnt++;
                    }
                    int d = y * stride + x * 4;
                    buf[d] = (byte)(sb / cnt); buf[d + 1] = (byte)(sg / cnt);
                    buf[d + 2] = (byte)(sr2 / cnt); buf[d + 3] = (byte)(sa / cnt);
                }
            }
        }
    }

    // =============== feed (verbatim port of DibOverlay.PollFeed) ===============
    void PollFeed()
    {
        try {
            if (!File.Exists(feedPath)) return;
            long len = new FileInfo(feedPath).Length;

            // First poll jumps to the current end of the file: history is never replayed.
            if (!feedPrimed) { feedPrimed = true; feedPos = len; return; }

            // Truncated / replaced file: continue from the new end, no replay.
            if (len < feedPos) { feedPos = len; return; }
            if (len == feedPos) return;

            string txt;
            using (var fs = new FileStream(feedPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
                fs.Seek(feedPos, SeekOrigin.Begin);
                int n = (int)(len - feedPos);
                byte[] buf = new byte[n];
                int read = fs.Read(buf, 0, n);
                txt = Encoding.UTF8.GetString(buf, 0, read);
            }

            // Only complete \n-terminated lines; a partial line stays for the next poll.
            int lastNl = txt.LastIndexOf('\n');
            if (lastNl < 0) return;
            string ok = txt.Substring(0, lastNl);
            feedPos += Encoding.UTF8.GetByteCount(ok) + 1;

            foreach (string line in ok.Split('\n')) {
                string s = line.Trim();
                if (s.Length == 0) continue;
                string t = JsonField(s, "t");
                if (!string.IsNullOrEmpty(t)) {
                    lock (queueLock) {
                        queue.Add(new FeedMsg { T = t });
                        while (queue.Count > 60) { queue.RemoveAt(0); dropQueue++; }
                    }
                }
            }
        } catch {
            // Keep the cursor where it is and retry next poll.
        }
    }

    static string JsonField(string json, string key)
    {
        string pat = "\"" + key + "\"";
        int i = json.IndexOf(pat, StringComparison.Ordinal);
        if (i < 0) return null;
        i += pat.Length;
        while (i < json.Length && (json[i] == ' ' || json[i] == '\t')) i++;
        if (i >= json.Length || json[i] != ':') return null;
        i++;
        while (i < json.Length && (json[i] == ' ' || json[i] == '\t')) i++;
        if (i >= json.Length || json[i] != '"') return null;
        i++;
        var sb = new StringBuilder();
        while (i < json.Length) {
            char c = json[i];
            if (c == '"') return sb.ToString();
            if (c == '\\' && i + 1 < json.Length) {
                i++;
                char e = json[i];
                if (e == 'n') sb.Append('\n');
                else if (e == 'r') sb.Append('\r');
                else if (e == 't') sb.Append('\t');
                else if (e == 'u' && i + 4 < json.Length) {
                    string hex = json.Substring(i + 1, 4);
                    int code;
                    if (int.TryParse(hex, NumberStyles.HexNumber, null, out code)) sb.Append((char)code);
                    i += 4;
                } else sb.Append(e);
                i++;
                continue;
            }
            sb.Append(c);
            i++;
        }
        return null;
    }

    // Hot-reloaded display config (every 500ms): opacity, laneGap, queuePolicy.
    // Same loose parsing and clamps as DibOverlay.PollCfg.
    void PollCfg()
    {
        if (string.IsNullOrEmpty(cfgPath)) return;
        try {
            if (!File.Exists(cfgPath)) return;
            string txt = File.ReadAllText(cfgPath, Encoding.UTF8);
            double? v = JsonNumber(txt, "opacity");
            if (v != null) opacity = Math.Max(0.2, Math.Min(1.0, v.Value));
            double? g = JsonNumber(txt, "laneGap");
            if (g != null) laneGap = (int)Math.Max(0, Math.Min(800, Math.Round(g.Value)));
            string qp = JsonField(txt, "queuePolicy");
            if (qp == "queue" || qp == "drop") queuePolicy = qp;
            RefreshAppliedAlpha();
        } catch {
            // Half-written file: keep current values, retry next poll.
        }
    }

    // Recompute QuantizedAlpha(opacity); if the byte changed, push it to the
    // root visual's effect group (or just keep it for per-tile DrawBitmap if the
    // effect group is not in use).
    void RefreshAppliedAlpha()
    {
        float na = QuantizedAlpha(opacity);
        if (Math.Abs(na - appliedAlpha) < 1e-7f) return;
        appliedAlpha = na;
        if (!effectOpacityOk || dcompEffect == null || dcomp == null) {
            VLog("cfg", "opacity alpha -> " + appliedAlpha.ToString("0.0000", CultureInfo.InvariantCulture) + " (per-tile path)");
            return;
        }
        try {
            int hr = dcompEffect.M04_SetOpacity(appliedAlpha);
            if (hr >= 0) hr = dcomp.M03_Commit();
            if (hr < 0) {
                effectOpacityOk = false;
                LogAlways("cfg", "effect group SetOpacity/Commit failed hr=" + Hex(hr) +
                    "; falling back to per-tile DrawBitmap opacity " + appliedAlpha.ToString("0.0000", CultureInfo.InvariantCulture));
            } else {
                VLog("cfg", "layer opacity updated via effect group: " + appliedAlpha.ToString("0.0000", CultureInfo.InvariantCulture));
            }
        } catch (Exception ex) {
            effectOpacityOk = false;
            LogAlways("cfg", "effect group SetOpacity threw " + ex.GetType().Name + "; falling back to per-tile DrawBitmap opacity");
        }
    }

    static double? JsonNumber(string json, string key)
    {
        string pat = "\"" + key + "\"";
        int i = json.IndexOf(pat, StringComparison.Ordinal);
        if (i < 0) return null;
        i += pat.Length;
        while (i < json.Length && (json[i] == ' ' || json[i] == '\t')) i++;
        if (i >= json.Length || json[i] != ':') return null;
        i++;
        while (i < json.Length && (json[i] == ' ' || json[i] == '\t')) i++;
        int start = i;
        while (i < json.Length) {
            char c = json[i];
            if ((c >= '0' && c <= '9') || c == '.' || c == '-' || c == '+' || c == 'e' || c == 'E') { i++; continue; }
            break;
        }
        if (i == start) return null;
        double d;
        if (!double.TryParse(json.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return null;
        if (double.IsNaN(d) || double.IsInfinity(d)) return null;
        return d;
    }

    void MakeDemo(double nowMs)
    {
        if (nowMs - lastDemoMs < demoInterval) return;
        lastDemoMs = nowMs;
        lock (queueLock) {
            queue.Add(new FeedMsg { T = demoWords[rand.Next(demoWords.Length)] });
            while (queue.Count > 60) { queue.RemoveAt(0); dropQueue++; }
        }
    }

    // Unconditional every 3s; "fps" is the render cadence (presented frames
    // while active, compositor/timer ticks while idle) per real elapsed window
    // (never zero while idle). Counters reset only after a successful write.
    void WriteStats(double nowMs)
    {
        try {
            var lanes = new HashSet<int>();
            for (int i = 0; i < items.Count; i++) lanes.Add(items[i].Lane);
            int queued = QueueCount();
            double elapsed = Math.Max(1.0, nowMs - statsWindowStartMs);
            double fps = pacedFrames * 1000.0 / elapsed;
            string opStr = opacity.ToString("0.00", CultureInfo.InvariantCulture);
            string json = string.Format(CultureInfo.InvariantCulture,
                "{{\"onscreen\":{0},\"queued\":{1},\"lanes\":{2},\"lanesUsed\":{3},\"dropQueue\":{4},\"dropOld\":{5},\"fps\":{6:N1},\"region\":\"{7}\",\"renderer\":\"gpu\",\"opacity\":{9},\"at\":{8},\"dropFull\":{10},\"queuePolicy\":\"{11}\",\"adapter\":\"{12}\",\"adapterMode\":\"{13}\"}}",
                items.Count, queued, laneCount, lanes.Count, dropQueue, dropOld,
                fps, region, DateTimeOffset.Now.ToUnixTimeSeconds(), opStr, dropFull, queuePolicy,
                JsonEsc(adapterName), EffectiveAdapterMode());
            File.WriteAllText(statsPath, json, new UTF8Encoding(false));
            statsWindowStartMs = nowMs;
            pacedFrames = 0;
            if (wantStats) {
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "fps={0:N1}  onscreen={1}  lanes={2}/{3}  queued={4}", fps, items.Count, lanes.Count, laneCount, queued));
            }
        } catch { }
    }

    // Mode actually in effect: the requested preference only when the device
    // really runs on the explicitly picked adapter; "auto" after any fallback
    // (no hardware adapter, device creation failed, init step failed).
    string EffectiveAdapterMode()
    {
        return (explicitAdapter && driverUsed == "HARDWARE") ? adapterMode : "auto";
    }

    static string JsonEsc(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    // =============== cleanup (render thread) ===============
    void CleanupGpu()
    {
        StopTileProducer();   // O8: stop the background tile producer first
        if (items.Count > 0) {
            for (int i = 0; i < items.Count; i++) ReleaseTile(items[i]);
            items.Clear();
        }
        if (laneLast != null) {
            for (int i = 0; i < laneLast.Length; i++) laneLast[i] = null;
        }
        Rel(dcompEffect); dcompEffect = null;
        effectOpacityOk = false;
        Rel(dcompVisual); dcompVisual = null;
        Rel(dcompTarget); dcompTarget = null;
        Rel(dcomp); dcomp = null;
        Rel(d2dTarget); d2dTarget = null;
        Rel(d2dCtx); d2dCtx = null;
        Rel(d2dDevice); d2dDevice = null;
        Rel(d2dFactory); d2dFactory = null;
        Rel(swapChain); swapChain = null;
        if (backbufferSurface != IntPtr.Zero) { try { Marshal.Release(backbufferSurface); } catch { } backbufferSurface = IntPtr.Zero; }
        Rel(factory2); factory2 = null;
        Rel(adapter); adapter = null;
        Rel(dxgiDevice); dxgiDevice = null;
        Rel(d3dDevice); d3dDevice = null;
        if (d3dContext != IntPtr.Zero) { try { Marshal.Release(d3dContext); } catch { } d3dContext = IntPtr.Zero; }
        // O8: render-thread measurement scratch + tile cache / waiter state
        try { if (measureSf != null) measureSf.Dispose(); } catch { }
        measureSf = null;
        try { if (measureG != null) measureG.Dispose(); } catch { }
        measureG = null;
        try { if (measureBmp != null) measureBmp.Dispose(); } catch { }
        measureBmp = null;
        measureReady = false;
        tileCache.Clear(); tileCacheLru.Clear(); tileCacheBytes = 0;
        tileWaiters.Clear();
        tilePending = 0;
        VLog("cleanup", "GPU objects released; tiles=" + (tilesAsync ? "async+lru" : "sync"));
    }
}
