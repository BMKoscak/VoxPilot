using System.Runtime.InteropServices;
using VoxPilot.Core;

namespace VoxPilot.Services;

public enum MicrophoneStatus { Closed, Open, NoDevice, Blocked }

/// <summary>
/// 16 kHz microphone capture that looks after itself. One thread owns the device and waits on an event, so there are
/// no driver callbacks to deadlock in. If audio stops arriving (headset unplugged, dock removed, laptop resumed,
/// driver reset) the device is reopened, with growing pauses while none is available.
/// </summary>
public sealed class MicrophoneService : IDisposable
{
    #region winmm / Core Audio

    [DllImport("winmm.dll")] private static extern int waveInOpen(out IntPtr handle, uint device, ref WaveFormat format, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveInAddBuffer(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveInStart(IntPtr handle);
    [DllImport("winmm.dll")] private static extern int waveInReset(IntPtr handle);
    [DllImport("winmm.dll")] private static extern int waveInClose(IntPtr handle);
    [DllImport("winmm.dll")] private static extern uint waveInGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "waveInGetDevCapsW")]
    private static extern int waveInGetDevCaps(IntPtr device, out WaveInCaps caps, int size);
    [DllImport("winmm.dll", EntryPoint = "waveInMessage")]
    private static extern int waveInMessage(IntPtr handle, uint message, out uint param1, out uint param2);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WaveInCaps
    {
        public ushort Mid, Pid;
        public uint DriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        public uint Formats;
        public ushort Channels, Reserved;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort Tag, Channels;
        public uint SamplesPerSec, AvgBytesPerSec;
        public ushort BlockAlign, BitsPerSample, Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public IntPtr Data;
        public uint BufferLength, BytesRecorded;
        public IntPtr User;
        public uint Flags, Loops;
        public IntPtr Next, Reserved;
    }

    private const uint WaveMapper = 0xFFFFFFFF;
    private const uint CallbackEvent = 0x00050000;
    private const uint HeaderDone = 0x00000001;
    private const uint DrvmMapperPreferredGet = 0x2015;
    private static readonly int HeaderSize = Marshal.SizeOf<WaveHeader>();

    #endregion

    private const int BufferCount = 8;
    private const int StallMs = 2000;

    private readonly object _gate = new();
    private Thread? _thread;
    private CancellationTokenSource? _stop;
    private volatile bool _reopen;
    private MicrophoneStatus _status = MicrophoneStatus.Closed;

    public string WantedDevice { get; set; } = "";
    public bool AvoidBluetooth { get; set; } = true;
    /// <summary>Name of the device in use, for Settings.</summary>
    public string ActiveDevice { get; private set; } = "";
    public MicrophoneStatus Status => _status;
    public bool IsRunning => _thread != null;

    /// <summary>Raised on the capture thread for every 50 ms of audio.</summary>
    public event Action<short[]>? FrameCaptured;
    /// <summary>Raised on the capture thread when the microphone opens, disappears or comes back.</summary>
    public event Action<MicrophoneStatus>? StatusChanged;

    public static List<MicrophoneDevice> ListDevices()
    {
        var list = new List<MicrophoneDevice>();
        uint count = waveInGetNumDevs();
        for (int i = 0; i < count; i++)
        {
            if (waveInGetDevCaps(i, out var caps, Marshal.SizeOf<WaveInCaps>()) != 0) continue;
            string name = (caps.Name ?? "").Trim();
            list.Add(new MicrophoneDevice(i, name.Length > 0 ? name : $"Microphone {i + 1}"));
        }
        return list;
    }

    private static string? DefaultDeviceName(List<MicrophoneDevice> devices)
    {
        // Asks winmm which device "Windows default" currently means.
        if (waveInMessage(unchecked((IntPtr)(int)WaveMapper), DrvmMapperPreferredGet, out uint id, out _) != 0) return null;
        return devices.FirstOrDefault(d => d.Id == (int)id)?.Name;
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_thread != null) return;
            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            _thread = new Thread(() => Run(token)) { IsBackground = true, Name = "VoxPilot microphone", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }
    }

    public void Stop()
    {
        Thread? thread;
        lock (_gate)
        {
            thread = _thread;
            _thread = null;
            _stop?.Cancel();
            _stop = null;
        }
        if (thread != null && thread != Thread.CurrentThread) thread.Join(1500);
    }

    /// <summary>Closes and reopens the device: another microphone was chosen, plugged in, or the laptop woke up.</summary>
    public void Restart() => _reopen = true;

    private void Run(CancellationToken stop)
    {
        int failures = 0;
        while (!stop.IsCancellationRequested)
        {
            _reopen = false;
            bool heardAnything = CaptureUntilTrouble(stop);
            if (stop.IsCancellationRequested) break;
            if (_reopen) { failures = 0; continue; }

            failures = heardAnything ? 1 : failures + 1;
            // 0.5 s, 1 s, 2 s ... at most 15 s. Plugging something in calls Restart and ends the wait early.
            long until = Environment.TickCount64 + Math.Min(15000, 500L << Math.Min(failures - 1, 5));
            while (Environment.TickCount64 < until && !_reopen && !stop.IsCancellationRequested) Thread.Sleep(100);
        }
        SetStatus(MicrophoneStatus.Closed);
    }

    /// <summary>Captures until told to stop, asked to reopen, or the device stops delivering. True if audio arrived.</summary>
    private bool CaptureUntilTrouble(CancellationToken stop)
    {
        var devices = ListDevices();
        if (devices.Count == 0) { ActiveDevice = ""; SetStatus(MicrophoneStatus.NoDevice); return false; }

        string? defaultName = DefaultDeviceName(devices);
        int id = MicrophonePicker.Pick(devices, WantedDevice, defaultName, AvoidBluetooth);
        var format = new WaveFormat
        {
            Tag = 1, Channels = 1, BitsPerSample = 16, BlockAlign = 2,
            SamplesPerSec = SpeechSegmenter.SampleRate, AvgBytesPerSec = SpeechSegmenter.SampleRate * 2,
        };

        using var ready = new AutoResetEvent(false);
        IntPtr readyHandle = ready.SafeWaitHandle.DangerousGetHandle();
        int rc = waveInOpen(out IntPtr handle, id < 0 ? WaveMapper : (uint)id, ref format, readyHandle, IntPtr.Zero, CallbackEvent);
        if (rc != 0 && id >= 0)
        {
            id = MicrophonePicker.SystemDefault;
            rc = waveInOpen(out handle, WaveMapper, ref format, readyHandle, IntPtr.Zero, CallbackEvent);
        }
        if (rc != 0) { ActiveDevice = ""; SetStatus(MicrophoneStatus.Blocked); return false; }

        ActiveDevice = (id >= 0 ? devices.FirstOrDefault(d => d.Id == id)?.Name : defaultName) ?? "";
        int bytes = SpeechSegmenter.SamplesPerFrame * 2;
        var headers = new IntPtr[BufferCount];
        var buffers = new IntPtr[BufferCount];
        bool heard = false;
        try
        {
            for (int i = 0; i < BufferCount; i++)
            {
                buffers[i] = Marshal.AllocHGlobal(bytes);
                headers[i] = Marshal.AllocHGlobal(HeaderSize);
                Marshal.StructureToPtr(new WaveHeader { Data = buffers[i], BufferLength = (uint)bytes }, headers[i], false);
                waveInPrepareHeader(handle, headers[i], HeaderSize);
                waveInAddBuffer(handle, headers[i], HeaderSize);
            }
            if (waveInStart(handle) != 0) { SetStatus(MicrophoneStatus.Blocked); return false; }

            int next = 0;
            long lastAudio = Environment.TickCount64;
            while (!stop.IsCancellationRequested && !_reopen)
            {
                ready.WaitOne(250);
                while (!stop.IsCancellationRequested)
                {
                    var header = Marshal.PtrToStructure<WaveHeader>(headers[next]);
                    if ((header.Flags & HeaderDone) == 0) break;
                    int samples = (int)header.BytesRecorded / 2;
                    short[]? frame = null;
                    if (samples > 0)
                    {
                        frame = new short[samples];
                        Marshal.Copy(header.Data, frame, 0, samples);
                    }
                    if (waveInAddBuffer(handle, headers[next], HeaderSize) != 0) return heard;
                    next = (next + 1) % BufferCount;
                    if (frame == null) continue;
                    lastAudio = Environment.TickCount64;
                    if (!heard) { heard = true; SetStatus(MicrophoneStatus.Open); }
                    FrameCaptured?.Invoke(frame);
                }
                if (Environment.TickCount64 - lastAudio > StallMs)
                {
                    SetStatus(MicrophoneStatus.NoDevice);
                    return heard;
                }
            }
            return heard;
        }
        finally
        {
            waveInReset(handle);
            for (int i = 0; i < BufferCount; i++)
            {
                if (headers[i] != IntPtr.Zero)
                {
                    waveInUnprepareHeader(handle, headers[i], HeaderSize);
                    Marshal.FreeHGlobal(headers[i]);
                }
                if (buffers[i] != IntPtr.Zero) Marshal.FreeHGlobal(buffers[i]);
            }
            waveInClose(handle);
        }
    }

    private void SetStatus(MicrophoneStatus status)
    {
        if (_status == status) return;
        _status = status;
        StatusChanged?.Invoke(status);
    }

    public void Dispose() => Stop();
}
