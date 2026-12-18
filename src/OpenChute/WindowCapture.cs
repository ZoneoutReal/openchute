using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace OpenChute;

internal sealed record CapturedWindow(PixelBounds Bounds, BitmapSource Image)
{
    internal string Encode(int maximumDimension = 1600, int quality = 88)
    {
        BitmapSource image = Image;
        if (Math.Max(Image.PixelWidth, Image.PixelHeight) > maximumDimension)
        {
            double scale = (double)maximumDimension / Math.Max(Image.PixelWidth, Image.PixelHeight);
            image = new TransformedBitmap(Image, new ScaleTransform(scale, scale));
        }

        using var buffer = new MemoryStream();
        var encoder = new JpegBitmapEncoder { QualityLevel = quality };
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(buffer);
        return "data:image/jpeg;base64," + Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length);
    }
}

internal static class WindowCapture
{
    private static readonly Guid CaptureInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid CaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid Direct3DDxgiAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    private static readonly Guid Texture2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

    internal static Task<CapturedWindow> GetFrameAsync(DesktopWindow target, CancellationToken token) =>
        CaptureAsync(target, null, token);

    internal static async Task StreamFramesAsync(DesktopWindow target, Action<CapturedWindow> frame, CancellationToken token)
    {
        await CaptureAsync(target, frame, token);
    }

    private static async Task<CapturedWindow> CaptureAsync(DesktopWindow target,
        Action<CapturedWindow>? streaming, CancellationToken token)
    {
        if (!GraphicsCaptureSession.IsSupported())
            throw new InvalidOperationException("Window capture is unavailable on this Windows display.");

        if (!target.TryGetBounds(out var bounds))
            throw new InvalidOperationException("Restore the selected window and try again.");

        var result = D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_0], out ID3D11Device? device, out ID3D11DeviceContext? context);
        if (result.Failure)
        {
            result = D3D11.D3D11CreateDevice(null, DriverType.Warp, DeviceCreationFlags.BgraSupport,
                [FeatureLevel.Level_11_0], out device, out context);
        }
        result.CheckError();

        using var d3d = device!;
        using var immediate = context!;
        using var dxgi = d3d.QueryInterface<IDXGIDevice>();
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out nint devicePointer));
        try
        {
            var winDevice = MarshalInterface<IDirect3DDevice>.FromAbi(devicePointer);
            var item = ItemForWindow(target.Handle);
            if (item.Size.Width is < 5 or > 8192 || item.Size.Height is < 5 or > 8192)
                throw new InvalidOperationException("The selected window is outside the supported capture size.");

            using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winDevice,
                DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
            using var session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = false;
            var ready = new TaskCompletionSource<BitmapSource>(TaskCreationOptions.RunContinuationsAsynchronously);
            var frameLock = new object();
            bool finished = false;
            long lastFrame = 0;
            var streamFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            void OnFrame(Direct3D11CaptureFramePool source, object args)
            {
                lock (frameLock)
                {
                    if (finished)
                        return;
                    try
                    {
                        using var frame = source.TryGetNextFrame();
                        if (frame is null)
                            return;
                        long now = Environment.TickCount64;
                        if (streaming is not null && now - lastFrame < 400)
                            return;
                        if (frame.ContentSize.Width != bounds.Width || frame.ContentSize.Height != bounds.Height)
                            throw new InvalidOperationException("The window size changed or Windows reported different capture bounds. Try again.");
                        var bitmap = ReadBitmap(frame.Surface, d3d, immediate,
                            frame.ContentSize.Width, frame.ContentSize.Height);
                        if (bitmap is not null)
                        {
                            lastFrame = now;
                            ready.TrySetResult(bitmap);
                            if (streaming is not null)
                                streaming(new(bounds, bitmap));
                        }
                    }
                    catch (Exception error)
                    {
                        ready.TrySetException(error);
                        if (streaming is not null)
                            streamFailed.TrySetException(error);
                    }
                }
            }

            void OnClosed(GraphicsCaptureItem source, object args)
            {
                var error = new InvalidOperationException("The selected window closed.");
                ready.TrySetException(error);
                if (streaming is not null)
                    streamFailed.TrySetException(error);
            }

            pool.FrameArrived += OnFrame;
            item.Closed += OnClosed;
            try
            {
                session.StartCapture();
                var bitmap = await ready.Task.WaitAsync(TimeSpan.FromSeconds(4), token);
                if (!target.TryGetBounds(out var latest) || latest != bounds)
                    throw new InvalidOperationException("The selected window changed during capture. Try again.");
                if (streaming is not null)
                    await streamFailed.Task.WaitAsync(token);
                return new(bounds, bitmap);
            }
            catch (TimeoutException)
            {
                throw new InvalidOperationException("Windows returned no usable window image. Restore the window and check that capture is allowed.");
            }
            finally
            {
                lock (frameLock)
                    finished = true;
                pool.FrameArrived -= OnFrame;
                item.Closed -= OnClosed;
            }
        }
        finally
        {
            Marshal.Release(devicePointer);
        }
    }

    private static BitmapSource? ReadBitmap(IDirect3DSurface surface, ID3D11Device device,
        ID3D11DeviceContext context, int width, int height)
    {
        using var texture = TextureForSurface(surface);
        var description = texture.Description;
        description.Usage = ResourceUsage.Staging;
        description.BindFlags = BindFlags.None;
        description.CPUAccessFlags = CpuAccessFlags.Read;
        description.MiscFlags = ResourceOptionFlags.None;
        using var staging = device.CreateTexture2D(description);
        context.CopyResource(staging, texture);
        context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None, out var mapped).CheckError();

        try
        {
            int stride = checked(width * 4);
            byte[] pixels = new byte[checked(height * stride)];
            for (int row = 0; row < height; row++)
                Marshal.Copy(mapped.DataPointer + checked((int)mapped.RowPitch * row), pixels, row * stride, stride);

            // Protected surfaces may return a zero-filled image.
            bool visible = false;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if ((pixels[i] | pixels[i + 1] | pixels[i + 2]) == 0)
                    continue;
                visible = true;
                break;
            }
            if (!visible)
                return null;

            var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
            bitmap.Freeze();
            return bitmap;
        }
        finally
        {
            context.Unmap(staging, 0);
        }
    }

    private static GraphicsCaptureItem ItemForWindow(nint window)
    {
        const string name = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(name, name.Length, out nint hstring));
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(hstring, in CaptureInterop, out nint factory));
            try
            {
                var create = Method<CreateForWindow>(factory, 3);
                Marshal.ThrowExceptionForHR(create(factory, window, in CaptureItem, out nint item));
                try
                {
                    return MarshalInspectable<GraphicsCaptureItem>.FromAbi(item);
                }
                finally
                {
                    Marshal.Release(item);
                }
            }
            finally
            {
                Marshal.Release(factory);
            }
        }
        finally
        {
            WindowsDeleteString(hstring);
        }
    }

    private static ID3D11Texture2D TextureForSurface(IDirect3DSurface surface)
    {
        nint pointer = MarshalInterface<IDirect3DSurface>.FromManaged(surface);
        try
        {
            var iid = Direct3DDxgiAccess;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(pointer, in iid, out nint access));
            try
            {
                var get = Method<GetInterface>(access, 3);
                Marshal.ThrowExceptionForHR(get(access, in Texture2D, out nint texture));
                return new ID3D11Texture2D(texture);
            }
            finally
            {
                Marshal.Release(access);
            }
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    private static T Method<T>(nint instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateForWindow(nint self, nint window, in Guid iid, out nint result);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetInterface(nint self, in Guid iid, out nint result);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint device);

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string name, int length, out nint hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(nint hstring);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(nint hstring, in Guid iid, out nint factory);
}
