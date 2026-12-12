namespace BlurCast.Core.Capture;

public sealed class CaptureErrorEventArgs : EventArgs
{
    public CaptureErrorEventArgs(string message, Exception? exception = null, bool recoverable = true)
    {
        Message = message;
        Exception = exception;
        Recoverable = recoverable;
    }

    public string Message { get; }
    public Exception? Exception { get; }
    public bool Recoverable { get; }
}

public sealed class CaptureSizeChangedEventArgs : EventArgs
{
    public CaptureSizeChangedEventArgs(int width, int height)
    {
        Width = width;
        Height = height;
    }

    public int Width { get; }
    public int Height { get; }
}
