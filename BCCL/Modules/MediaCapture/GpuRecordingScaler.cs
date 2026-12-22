using System.Windows;
using Vortice;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace BCCL;

internal sealed class GpuRecordingScaler : IDisposable
{
    private readonly ID3D11VideoDevice videoDevice;
    private readonly ID3D11VideoContext1 videoContext;
    private readonly ID3D11VideoProcessorEnumerator enumerator;
    private readonly ID3D11VideoProcessor processor;
    private readonly ID3D11Texture2D output;
    private readonly ID3D11VideoProcessorOutputView outputView;
    private readonly VideoProcessorStream[] streams = new VideoProcessorStream[1];

    public GpuRecordingScaler(ID3D11Device device, ID3D11DeviceContext context, int inputWidth, int inputHeight, int width, int height)
    {
        SourceWidth = inputWidth;
        SourceHeight = inputHeight;
        try
        {
            videoDevice = device.QueryInterface<ID3D11VideoDevice>();
            videoContext = context.QueryInterface<ID3D11VideoContext1>();
            var description = new VideoProcessorContentDescription
            {
                InputFrameFormat = VideoFrameFormat.Progressive,
                // Matching rates keep the video processor in one-input, one-output mode.
                InputFrameRate = new Rational(60, 1), OutputFrameRate = new Rational(60, 1),
                InputWidth = (uint)inputWidth, InputHeight = (uint)inputHeight,
                OutputWidth = (uint)width, OutputHeight = (uint)height,
                Usage = VideoUsage.OptimalSpeed
            };
            videoDevice.CreateVideoProcessorEnumerator(ref description, out enumerator).CheckError();
            videoDevice.CreateVideoProcessor(enumerator, 0, out processor).CheckError();
            output = device.CreateTexture2D(new Texture2DDescription(Format.NV12, (uint)width, (uint)height,
                1, 1, BindFlags.RenderTarget));
            videoDevice.CreateVideoProcessorOutputView(output, enumerator,
                new VideoProcessorOutputViewDescription { ViewDimension = VideoProcessorOutputViewDimension.Texture2D }, out outputView).CheckError();
            videoContext.VideoProcessorSetStreamAutoProcessingMode(processor, 0, false);
            videoContext.VideoProcessorSetStreamColorSpace1(processor, 0, ColorSpaceType.RgbFullG22NoneP709);
            videoContext.VideoProcessorSetOutputColorSpace1(processor, ColorSpaceType.YcbcrStudioG22LeftP709);
            videoContext.VideoProcessorSetOutputBackgroundColor(processor, false, default);
        }
        catch { Dispose(); throw; }
    }

    public int SourceWidth { get; }
    public int SourceHeight { get; }

    public ID3D11Texture2D Scale(ID3D11Texture2D frame, Int32Rect source, Int32Rect destination)
    {
        videoDevice.CreateVideoProcessorInputView(frame, enumerator,
            new VideoProcessorInputViewDescription { ViewDimension = VideoProcessorInputViewDimension.Texture2D }, out var input).CheckError();
        using (input)
        {
            videoContext.VideoProcessorSetStreamSourceRect(processor, 0, true, Rect(source));
            videoContext.VideoProcessorSetStreamDestRect(processor, 0, true, Rect(destination));
            streams[0] = new VideoProcessorStream { Enable = true, InputSurface = input };
            videoContext.VideoProcessorBlt(processor, outputView, 0, 1, streams).CheckError();
        }
        return output;
    }

    private static RawRect Rect(Int32Rect rect) => new(rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height);

    public void Dispose()
    {
        outputView?.Dispose();
        output?.Dispose();
        processor?.Dispose();
        enumerator?.Dispose();
        videoContext?.Dispose();
        videoDevice?.Dispose();
    }
}
