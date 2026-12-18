using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace OpenChute;

internal sealed record WindowObservation(CapturedWindow? Frame, IReadOnlyList<ControlSnapshot> Controls)
{
    internal static async Task<WindowObservation> ReadAsync(
        DesktopWindow target, PixelBounds bounds, bool captureImage, CancellationToken token)
    {
        Task<IReadOnlyList<ControlSnapshot>> controls = ReadControlsAsync(target, bounds, captureImage, token);
        if (!captureImage)
            return new(null, await controls);

        Task<CapturedWindow> frame = WindowCapture.GetFrameAsync(target, token);
        await Task.WhenAll(frame, controls);
        return new(await frame, await controls);
    }

    private static async Task<IReadOnlyList<ControlSnapshot>> ReadControlsAsync(
        DesktopWindow target, PixelBounds bounds, bool captureImage, CancellationToken token)
    {
        try
        {
            return await Task.Run(() => WindowAutomation.Read(target, bounds, token), token)
                .WaitAsync(TimeSpan.FromSeconds(10), token);
        }
        catch (Exception error) when (captureImage && (error is TimeoutException or COMException or ElementNotAvailableException))
        {
            // Vision can still answer or point. With no verified controls it cannot submit an action.
            return [];
        }
    }
}
