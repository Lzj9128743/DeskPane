// Copyright (c) DeskPane. All rights reserved.

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DeskPane.Platform;

namespace DeskPane.Helpers;

/// <summary>
/// Starts a native Win32 OLE file drag (<c>ole32!DoDragDrop</c>) from an STA UI thread
/// with Windows Shell native drag-image visuals (<c>CLSID_DragDropHelper</c> / <c>IDragSourceHelper</c>).
/// Used when WinUI 3's XAML <c>UIElement.CanDrag</c> / <c>StartDragAsync</c>
/// is unavailable (such as elevated / UAC-disabled Administrator desktop sessions).
/// </summary>
internal static unsafe partial class NativeFileDragOutHelper
{
    private const uint DropEffectNone = 0;
    private const uint DropEffectCopy = 1;
    private const uint DropEffectMove = 2;
    private const uint DropEffectLink = 4;

    private const uint MkLButton = 0x0001;
    private const int SOk = 0;
    private const int ENoInterface = unchecked((int)0x80004002);
    private const int DragDropSDrop = 0x00040100;
    private const int DragDropSCancel = 0x00040101;
    private const int DragDropSUseDefaultCursors = 0x00040102;

    private const uint ClsctxInprocServer = 0x1;
    private const uint FileAttributeDirectory = 0x10;
    private const uint FileAttributeNormal = 0x80;

    private static readonly Guid IidIUnknown = new("00000000-0000-0000-C000-000000000046");
    private static readonly Guid IidIDropSource = new("00000121-0000-0000-C000-000000000046");
    private static readonly Guid ClsidDragDropHelper = new("4657278A-411B-11D2-839A-00C04FD918D0");
    private static readonly Guid IidIDragSourceHelper = new("DE5BF786-477A-11D2-839D-00C04FD918D0");

    [LibraryImport("ole32.dll")]
    private static partial int DoDragDrop(
        nint pDataObj,
        nint pDropSource,
        uint dwOKEffects,
        out uint pdwEffect);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(
        in Guid rclsid,
        nint pUnkOuter,
        uint dwClsContext,
        in Guid riid,
        out nint ppv);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint hObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int Cx;
        public int Cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ShDragImage
    {
        public NativeSize SizeDragImage;
        public NativePoint PtOffset;
        public nint HbmpDragImage;
        public uint CrColorKey;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DropSourceVtbl
    {
        public delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int> QueryInterface;
        public delegate* unmanaged[Stdcall]<nint, uint> AddRef;
        public delegate* unmanaged[Stdcall]<nint, uint> Release;
        public delegate* unmanaged[Stdcall]<nint, int, uint, int> QueryContinueDrag;
        public delegate* unmanaged[Stdcall]<nint, uint, int> GiveFeedback;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeDropSourceInstance
    {
        public DropSourceVtbl* Vtbl;
    }

    private static readonly DropSourceVtbl* s_vtbl;
    private static readonly NativeDropSourceInstance* s_singletonDropSource;

    static NativeFileDragOutHelper()
    {
        s_vtbl = (DropSourceVtbl*)RuntimeHelpers.AllocateTypeAssociatedMemory(
            typeof(NativeFileDragOutHelper),
            sizeof(DropSourceVtbl));
        s_vtbl->QueryInterface = &QueryInterface;
        s_vtbl->AddRef = &AddRef;
        s_vtbl->Release = &Release;
        s_vtbl->QueryContinueDrag = &QueryContinueDrag;
        s_vtbl->GiveFeedback = &GiveFeedback;

        s_singletonDropSource = (NativeDropSourceInstance*)RuntimeHelpers.AllocateTypeAssociatedMemory(
            typeof(NativeFileDragOutHelper),
            sizeof(NativeDropSourceInstance));
        s_singletonDropSource->Vtbl = s_vtbl;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int QueryInterface(nint self, Guid* riid, nint* ppvObject)
    {
        if (ppvObject is null)
        {
            return ENoInterface;
        }

        if (riid is not null && (*riid == IidIUnknown || *riid == IidIDropSource))
        {
            *ppvObject = self;
            return SOk;
        }

        *ppvObject = 0;
        return ENoInterface;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint AddRef(nint self) => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint Release(nint self) => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int QueryContinueDrag(nint self, int fEscapePressed, uint grfKeyState)
    {
        if (fEscapePressed != 0)
        {
            return DragDropSCancel;
        }

        if ((grfKeyState & MkLButton) == 0)
        {
            return DragDropSDrop;
        }

        return SOk;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GiveFeedback(nint self, uint dwEffect) =>
        DragDropSUseDefaultCursors;

    /// <summary>
    /// Runs a synchronous OLE drag-and-drop operation for the given file/folder paths,
    /// attaching a native Shell drag visual (icon preview following the cursor).
    /// </summary>
    public static bool DoDragDropFiles(IReadOnlyList<string> paths, out uint performedEffect)
    {
        performedEffect = DropEffectNone;
        if (paths is null || paths.Count == 0)
        {
            return false;
        }

        if (!ShellDataObjectBuilder.TryCreateHdropDataObject(paths, out nint dataObject) ||
            dataObject == 0)
        {
            return false;
        }

        try
        {
            TryAttachShellDragImage(dataObject, paths);

            int hr = DoDragDrop(
                dataObject,
                (nint)s_singletonDropSource,
                DropEffectMove | DropEffectCopy | DropEffectLink,
                out performedEffect);
            return hr == DragDropSDrop && performedEffect != DropEffectNone;
        }
        catch (Exception ex)
        {
            App.Log($"[NativeDragOut] DoDragDrop failed: {ex.Message}");
            return false;
        }
        finally
        {
            ShellDropDelegator.ReleaseObject(dataObject);
        }
    }

    private static void TryAttachShellDragImage(nint dataObject, IReadOnlyList<string> paths)
    {
        nint dragSourceHelper = 0;
        nint hBitmap = 0;
        try
        {
            int hr = CoCreateInstance(
                in ClsidDragDropHelper,
                0,
                ClsctxInprocServer,
                in IidIDragSourceHelper,
                out dragSourceHelper);
            if (hr < 0 || dragSourceHelper == 0)
            {
                return;
            }

            const int imageSize = 72;
            hBitmap = CreateDragPreviewBitmap(paths[0], paths.Count, imageSize);
            if (hBitmap == 0)
            {
                return;
            }

            var dragImage = new ShDragImage
            {
                SizeDragImage = new NativeSize { Cx = imageSize, Cy = imageSize },
                PtOffset = new NativePoint { X = imageSize / 2, Y = imageSize / 2 },
                HbmpDragImage = hBitmap,
                CrColorKey = 0xFFFFFFFFu // CLR_NONE: preserve per-pixel alpha
            };

            // IDragSourceHelper vtable: 0=QI, 1=AddRef, 2=Release, 3=InitializeFromBitmap
            nint* vtbl = *(nint**)dragSourceHelper;
            var initFromBitmap = (delegate* unmanaged[Stdcall]<nint, ShDragImage*, nint, int>)vtbl[3];
            int initHr = initFromBitmap(dragSourceHelper, &dragImage, dataObject);
            if (initHr >= 0)
            {
                // Ownership of HBITMAP transfers to the drag helper on success.
                hBitmap = 0;
            }
        }
        catch (Exception ex)
        {
            App.LogVerbose($"[NativeDragOut] Shell drag image skipped: {ex.Message}");
        }
        finally
        {
            if (hBitmap != 0)
            {
                DeleteObject(hBitmap);
            }

            if (dragSourceHelper != 0)
            {
                nint* vtbl = *(nint**)dragSourceHelper;
                var release = (delegate* unmanaged[Stdcall]<nint, uint>)vtbl[2];
                release(dragSourceHelper);
            }
        }
    }

    private static nint CreateDragPreviewBitmap(string primaryPath, int itemCount, int canvasSize)
    {
        using Bitmap? rawIcon = ExtractShellIconBitmap(primaryPath);
        if (rawIcon is null)
        {
            return 0;
        }

        using var canvas = new Bitmap(canvasSize, canvasSize, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(canvas))
        {
            g.Clear(Color.Transparent);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int pad = 6;
            int drawSize = canvasSize - pad * 2;
            g.DrawImage(rawIcon, new Rectangle(pad, pad, drawSize, drawSize));

            if (itemCount > 1)
            {
                string badge = itemCount > 99 ? "99+" : itemCount.ToString();
                using var font = new Font("Segoe UI", 10f, FontStyle.Bold, GraphicsUnit.Point);
                SizeF textSize = g.MeasureString(badge, font);
                int badgeW = Math.Max(22, (int)Math.Ceiling(textSize.Width) + 8);
                int badgeH = 20;
                int bx = canvasSize - badgeW - 2;
                int by = canvasSize - badgeH - 2;
                using var bgBrush = new SolidBrush(Color.FromArgb(230, 0, 120, 212));
                using var fgBrush = new SolidBrush(Color.White);
                g.FillEllipse(bgBrush, bx, by, badgeW, badgeH);
                g.DrawString(
                    badge,
                    font,
                    fgBrush,
                    bx + (badgeW - textSize.Width) / 2f,
                    by + (badgeH - textSize.Height) / 2f);
            }
        }

        return canvas.GetHbitmap(Color.FromArgb(0));
    }

    private static Bitmap? ExtractShellIconBitmap(string path)
    {
        var shinfo = new ShellIconNativeMethods.SHFILEINFO();
        uint attrs = Directory.Exists(path) ? FileAttributeDirectory : FileAttributeNormal;

        // First try Jumbo / ExtraLarge from system image list for crisp high-DPI drag visual.
        IntPtr hImg = ShellIconNativeMethods.SHGetFileInfo(
            path,
            attrs,
            ref shinfo,
            (uint)Marshal.SizeOf(shinfo),
            ShellIconNativeMethods.SHGFI_SYSICONINDEX |
            ShellIconNativeMethods.SHGFI_USEFILEATTRIBUTES);

        if (hImg != IntPtr.Zero)
        {
            foreach (int shil in new[] { ShellIconNativeMethods.SHIL_EXTRALARGE, ShellIconNativeMethods.SHIL_JUMBO })
            {
                IntPtr imageListPtr = IntPtr.Zero;
                IntPtr iconHandle = IntPtr.Zero;
                try
                {
                    Guid iid = ShellIconNativeMethods.IImageListIid;
                    if (ShellIconNativeMethods.SHGetImageList(shil, ref iid, ref imageListPtr) == 0 &&
                        imageListPtr != IntPtr.Zero &&
                        ShellIconNativeMethods.ImageListGetIcon(
                            imageListPtr,
                            shinfo.iIcon,
                            ShellIconNativeMethods.ILD_TRANSPARENT,
                            ref iconHandle) == 0 &&
                        iconHandle != IntPtr.Zero)
                    {
                        using var icon = Icon.FromHandle(iconHandle);
                        return icon.ToBitmap();
                    }
                }
                catch
                {
                    // Fall through to SHGFI_ICON
                }
                finally
                {
                    if (iconHandle != IntPtr.Zero)
                    {
                        ShellIconNativeMethods.DestroyIcon(iconHandle);
                    }

                    if (imageListPtr != IntPtr.Zero)
                    {
                        Marshal.Release(imageListPtr);
                    }
                }
            }
        }

        var fallbackInfo = new ShellIconNativeMethods.SHFILEINFO();
        IntPtr fallbackImg = ShellIconNativeMethods.SHGetFileInfo(
            path,
            attrs,
            ref fallbackInfo,
            (uint)Marshal.SizeOf(fallbackInfo),
            ShellIconNativeMethods.SHGFI_ICON |
            ShellIconNativeMethods.SHGFI_LARGEICON |
            ShellIconNativeMethods.SHGFI_USEFILEATTRIBUTES);
        if (fallbackImg == IntPtr.Zero || fallbackInfo.hIcon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            using var icon = Icon.FromHandle(fallbackInfo.hIcon);
            return icon.ToBitmap();
        }
        finally
        {
            ShellIconNativeMethods.DestroyIcon(fallbackInfo.hIcon);
        }
    }
}
