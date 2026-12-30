using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DesktopZoomRecorder.Services;

public sealed class WasapiLoopbackRecorder : IDisposable
{
    private const int ClsctxAll = 23;
    private const int EDataFlowRender = 0;
    private const int ERoleConsole = 0;
    private const int DeviceStateActive = 0x00000001;
    private const int StgmRead = 0;
    private const ushort VtLpwstr = 31;
    private const int AudclntSharemodeShared = 0;
    private const int AudclntStreamflagsLoopback = 0x00020000;
    private const int AudclntBufferflagsSilent = 0x00000002;

    private IAudioClient? _audioClient;
    private IAudioCaptureClient? _captureClient;
    private IMMDevice? _device;
    private WaveFormatExtensible? _format;
    private FileStream? _stream;
    private BinaryWriter? _writer;
    private CancellationTokenSource? _captureCancellation;
    private Task? _captureTask;
    private long _dataBytes;

    public bool IsRecording => _captureTask is not null;

    public async Task StartAsync(string outputPath, string? deviceId = null, CancellationToken cancellationToken = default)
    {
        if (_captureTask is not null)
        {
            throw new InvalidOperationException("本机音频录制已经在运行。");
        }

        var enumerator = (IMMDeviceEnumerator)(object)new MMDeviceEnumerator();
        IMMDevice device;
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(EDataFlowRender, ERoleConsole, out device));
        }
        else
        {
            Marshal.ThrowExceptionForHR(enumerator.GetDevice(deviceId, out device));
        }

        _device = device;
        Marshal.ThrowExceptionForHR(device.Activate(typeof(IAudioClient).GUID, ClsctxAll, IntPtr.Zero, out var audioClientObject));
        _audioClient = (IAudioClient)audioClientObject;

        Marshal.ThrowExceptionForHR(_audioClient.GetMixFormat(out var formatPointer));
        try
        {
            _format = Marshal.PtrToStructure<WaveFormatExtensible>(formatPointer);
            var requestedDuration = 10_000_000L;
            Marshal.ThrowExceptionForHR(_audioClient.Initialize(AudclntSharemodeShared, AudclntStreamflagsLoopback, requestedDuration, 0, formatPointer, sessionGuid: IntPtr.Zero));
        }
        finally
        {
            Marshal.FreeCoTaskMem(formatPointer);
        }

        Marshal.ThrowExceptionForHR(_audioClient.GetService(typeof(IAudioCaptureClient).GUID, out var captureClientObject));
        _captureClient = (IAudioCaptureClient)captureClientObject;

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        _stream = File.Create(outputPath);
        _writer = new BinaryWriter(_stream);
        WriteWaveHeader(_writer, _format.Value, 0);
        _dataBytes = 0;

        _captureCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Marshal.ThrowExceptionForHR(_audioClient.Start());
        _captureTask = Task.Run(() => CaptureLoopAsync(_captureCancellation.Token), CancellationToken.None);
        await Task.CompletedTask;
    }

    public static IReadOnlyList<PlaybackDevice> GetPlaybackDevices()
    {
        return [new PlaybackDevice(string.Empty, "默认播放设备")];
    }

    private static string? ReadFriendlyName(IMMDevice device)
    {
        Marshal.ThrowExceptionForHR(device.OpenPropertyStore(StgmRead, out var propertyStore));
        try
        {
            var key = new PropertyKey(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
            Marshal.ThrowExceptionForHR(propertyStore.GetValue(ref key, out var value));
            try
            {
                return value.Vt == VtLpwstr && value.Pointer != IntPtr.Zero
                    ? Marshal.PtrToStringUni(value.Pointer)
                    : null;
            }
            finally
            {
                PropVariantClear(ref value);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(propertyStore);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_captureTask is null)
        {
            return;
        }

        _audioClient?.Stop();
        await DrainPendingPacketsAsync();
        _captureCancellation?.Cancel();
        try
        {
            await _captureTask.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            if (_dataBytes == 0)
            {
                throw;
            }
        }

        if (_writer is not null && _format is not null)
        {
            _stream!.Seek(0, SeekOrigin.Begin);
            WriteWaveHeader(_writer, _format.Value, _dataBytes);
        }

        _writer?.Dispose();
        _stream?.Dispose();
        _writer = null;
        _stream = null;
        _captureTask = null;
        _captureCancellation?.Dispose();
        _captureCancellation = null;
        ReleaseComObjects();
    }

    public void Dispose()
    {
        _captureCancellation?.Cancel();
        try
        {
            _captureTask?.Wait(500);
        }
        catch
        {
        }

        _writer?.Dispose();
        _stream?.Dispose();
        _captureCancellation?.Dispose();
        ReleaseComObjects();
    }

    private async Task CaptureLoopAsync(CancellationToken cancellationToken)
    {
        var format = _format ?? throw new InvalidOperationException("本机音频格式未初始化。");
        var frameBytes = format.BlockAlign;
        var silenceBuffer = Array.Empty<byte>();

        while (!cancellationToken.IsCancellationRequested)
        {
            if (_captureClient is null || _writer is null)
            {
                return;
            }

            Marshal.ThrowExceptionForHR(_captureClient.GetNextPacketSize(out var packetFrames));
            if (packetFrames == 0)
            {
                await Task.Delay(10, cancellationToken);
                continue;
            }

            Marshal.ThrowExceptionForHR(_captureClient.GetBuffer(out var data, out var framesAvailable, out var flags, out _, out _));
            try
            {
                var byteCount = checked((int)(framesAvailable * frameBytes));
                if ((flags & AudclntBufferflagsSilent) != 0)
                {
                    if (silenceBuffer.Length < byteCount)
                    {
                        silenceBuffer = new byte[byteCount];
                    }

                    _writer.Write(silenceBuffer, 0, byteCount);
                }
                else
                {
                    var buffer = new byte[byteCount];
                    Marshal.Copy(data, buffer, 0, byteCount);
                    _writer.Write(buffer);
                }

                _dataBytes += byteCount;
            }
            finally
            {
                _captureClient.ReleaseBuffer(framesAvailable);
            }
        }
    }

    private async Task DrainPendingPacketsAsync()
    {
        if (_captureClient is null || _writer is null || _format is null)
        {
            return;
        }

        var frameBytes = _format.Value.BlockAlign;
        for (var i = 0; i < 20; i++)
        {
            Marshal.ThrowExceptionForHR(_captureClient.GetNextPacketSize(out var packetFrames));
            if (packetFrames == 0)
            {
                await Task.Delay(5);
                continue;
            }

            Marshal.ThrowExceptionForHR(_captureClient.GetBuffer(out var data, out var framesAvailable, out var flags, out _, out _));
            try
            {
                var byteCount = checked((int)(framesAvailable * frameBytes));
                var buffer = new byte[byteCount];
                if ((flags & AudclntBufferflagsSilent) == 0)
                {
                    Marshal.Copy(data, buffer, 0, byteCount);
                }

                _writer.Write(buffer);
                _dataBytes += byteCount;
            }
            finally
            {
                _captureClient.ReleaseBuffer(framesAvailable);
            }
        }
    }

    private static void WriteWaveHeader(BinaryWriter writer, WaveFormatExtensible format, long dataBytes)
    {
        writer.Write("RIFF"u8);
        writer.Write((uint)Math.Min(uint.MaxValue, 36 + dataBytes));
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write((uint)format.CbSize + 18u);
        writer.Write(format.FormatTag);
        writer.Write(format.Channels);
        writer.Write(format.SamplesPerSec);
        writer.Write(format.AvgBytesPerSec);
        writer.Write(format.BlockAlign);
        writer.Write(format.BitsPerSample);
        writer.Write(format.CbSize);
        if (format.CbSize >= 22)
        {
            writer.Write(format.ValidBitsPerSample);
            writer.Write(format.ChannelMask);
            writer.Write(format.SubFormat.ToByteArray());
        }

        writer.Write("data"u8);
        writer.Write((uint)Math.Min(uint.MaxValue, dataBytes));
    }

    private void ReleaseComObjects()
    {
        if (_captureClient is not null)
        {
            Marshal.ReleaseComObject(_captureClient);
            _captureClient = null;
        }

        if (_audioClient is not null)
        {
            Marshal.ReleaseComObject(_audioClient);
            _audioClient = null;
        }

        if (_device is not null)
        {
            Marshal.ReleaseComObject(_device);
            _device = null;
        }
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private sealed class MMDeviceEnumerator;

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int stateMask, [MarshalAs(UnmanagedType.Interface)] out IMMDeviceCollection devices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-C0DDBA27A1B5")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        int GetCount(out uint count);
        int Item(uint index, out IMMDevice device);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate([MarshalAs(UnmanagedType.LPStruct)] Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object interfacePointer);
        int OpenPropertyStore(int access, out IPropertyStore properties);
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        int GetCount(out uint propertyCount);
        int GetAt(uint propertyIndex, out PropertyKey key);
        int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport]
    [Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        int Initialize(int shareMode, int streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr formatPointer, IntPtr sessionGuid);
        int GetBufferSize(out uint bufferFrameCount);
        int GetStreamLatency(out long latency);
        int GetCurrentPadding(out uint currentPadding);
        int IsFormatSupported(int shareMode, IntPtr formatPointer, out IntPtr closestMatch);
        int GetMixFormat(out IntPtr formatPointer);
        int GetDevicePeriod(out long defaultDevicePeriod, out long minimumDevicePeriod);
        int Start();
        int Stop();
        int Reset();
        int SetEventHandle(IntPtr eventHandle);
        int GetService([MarshalAs(UnmanagedType.LPStruct)] Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport]
    [Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        int GetBuffer(out IntPtr data, out uint numFramesToRead, out int flags, out ulong devicePosition, out ulong qpcPosition);
        int ReleaseBuffer(uint numFramesRead);
        int GetNextPacketSize(out uint numFramesInNextPacket);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveFormatExtensible
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort CbSize;
        public ushort ValidBitsPerSample;
        public uint ChannelMask;
        public Guid SubFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid formatId, uint propertyId)
    {
        public Guid FormatId = formatId;
        public uint PropertyId = propertyId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Vt;
        private readonly ushort _reserved1;
        private readonly ushort _reserved2;
        private readonly ushort _reserved3;
        public IntPtr Pointer;
        private readonly int _reserved4;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant propVariant);

    public sealed record PlaybackDevice(string Id, string DisplayName)
    {
        public override string ToString() => DisplayName;
    }
}
