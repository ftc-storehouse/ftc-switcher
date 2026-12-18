using System.Runtime.InteropServices;

namespace FtcSwitcher;

internal enum SmtcPlaybackStatus
{
    Closed = 0,
    Opened = 1,
    Changing = 2,
    Stopped = 3,
    Playing = 4,
    Paused = 5
}

internal readonly record struct SmtcMediaSnapshot(
    string SourceAppId,
    string Title,
    string Artist,
    string AlbumTitle,
    SmtcPlaybackStatus PlaybackStatus,
    TimeSpan Position,
    TimeSpan Duration,
    DateTime ObservedUtc)
{
    public bool IsPlaying => PlaybackStatus == SmtcPlaybackStatus.Playing;

    public double ProgressRatio => Duration > TimeSpan.Zero
        ? Math.Clamp(Position.TotalSeconds / Duration.TotalSeconds, 0.0, 1.0)
        : 0.0;
}

/// <summary>
/// Zero-NuGet, read-only Windows SMTC (GlobalSystemMediaTransportControls) media status monitor (06 T-13).
/// Uses direct WinRT COM ABI interop (<c>combase.dll</c>) without managed WinRT projections, audio recording,
/// or screen capture. Silently degrades to <c>null</c> on any failure or when no active media session exists.
/// </summary>
internal sealed class SmtcMediaMonitor
{
    public const int DefaultQueryTimeoutMs = 1000;

    private readonly Func<int, CancellationToken, SmtcMediaSnapshot?> _probe;
    private readonly Func<DateTime> _utcNow;
    private readonly int _queryTimeoutMs;
    private readonly object _gate = new();

    private bool _isEnabled = true;
    private int _consecutiveFailures;
    private SmtcMediaSnapshot? _lastSnapshot;

    public SmtcMediaMonitor(
        int queryTimeoutMs = DefaultQueryTimeoutMs,
        Func<DateTime>? utcNow = null)
        : this(null, queryTimeoutMs, utcNow)
    {
    }

    internal SmtcMediaMonitor(
        Func<int, CancellationToken, SmtcMediaSnapshot?>? probeOverride,
        int queryTimeoutMs = DefaultQueryTimeoutMs,
        Func<DateTime>? utcNow = null)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _queryTimeoutMs = Math.Clamp(queryTimeoutMs, 50, 10_000);
        _probe = probeOverride ?? ((timeoutMs, ct) => NativeWinRtSmtc.TryQueryCurrentSession(timeoutMs, _utcNow, ct));
    }

    public bool IsEnabled
    {
        get { lock (_gate) return _isEnabled; }
        set { lock (_gate) _isEnabled = value; }
    }

    public int ConsecutiveFailures
    {
        get { lock (_gate) return _consecutiveFailures; }
    }

    public SmtcMediaSnapshot? LastSnapshot
    {
        get { lock (_gate) return _lastSnapshot; }
    }

    public SmtcMediaSnapshot? TryGetCurrentSnapshot(CancellationToken cancellationToken = default)
    {
        if (!IsEnabled || cancellationToken.IsCancellationRequested)
            return null;

        try
        {
            SmtcMediaSnapshot? snapshot;
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                // Avoid blocking an STA UI thread while polling WinRT IAsyncOperation.
                var task = Task.Run(() => _probe(_queryTimeoutMs, cancellationToken), cancellationToken);
                if (!task.Wait(_queryTimeoutMs + 250, cancellationToken))
                {
                    RecordFailure();
                    return null;
                }
                snapshot = task.GetAwaiter().GetResult();
            }
            else
            {
                snapshot = _probe(_queryTimeoutMs, cancellationToken);
            }

            return NormalizeAndRecordSuccess(snapshot);
        }
        catch
        {
            RecordFailure();
            return null;
        }
    }

    public async Task<SmtcMediaSnapshot?> GetCurrentSnapshotAsync(CancellationToken cancellationToken = default)
    {
        if (!IsEnabled || cancellationToken.IsCancellationRequested)
            return null;

        try
        {
            var snapshot = await Task.Run(() => _probe(_queryTimeoutMs, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            return NormalizeAndRecordSuccess(snapshot);
        }
        catch
        {
            RecordFailure();
            return null;
        }
    }

    private SmtcMediaSnapshot? NormalizeAndRecordSuccess(SmtcMediaSnapshot? snapshot)
    {
        if (snapshot is { PlaybackStatus: SmtcPlaybackStatus.Closed } s
            && string.IsNullOrWhiteSpace(s.Title)
            && string.IsNullOrWhiteSpace(s.Artist))
        {
            snapshot = null;
        }

        lock (_gate)
        {
            _consecutiveFailures = 0;
            _lastSnapshot = snapshot;
        }
        return snapshot;
    }

    private void RecordFailure()
    {
        lock (_gate)
        {
            _consecutiveFailures++;
            _lastSnapshot = null;
        }
    }

    // ==================== Direct Native WinRT COM ABI SMTC (0 NuGet, Read-Only) ====================

    private static class NativeWinRtSmtc
    {
        private const int RoInitMultithreaded = 1;
        private const int RpcEChangedMode = unchecked((int)0x80010106);

        private const string SessionManagerRuntimeClass =
            "Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager";

        // Verified against Windows SDK 10.0.22621.0 winrt/windows.media.control.h
        private static readonly Guid IidSessionManagerStatics = new("2050c4ee-11a0-57de-aed7-c97c70338245");
        private static readonly Guid IidSessionManager = new("cace8eac-e86e-504a-ab31-5ff8ff1bce49");
        private static readonly Guid IidSession = new("7148c835-9b14-5ae2-ab85-dc9b1c14e1a8");
        private static readonly Guid IidMediaProperties = new("68856cf6-adb4-54b2-ac16-05837907acb6");
        private static readonly Guid IidPlaybackInfo = new("94b4b6cf-e8ba-51ad-87a7-c10ade106127");
        private static readonly Guid IidTimelineProperties = new("ede34136-6f25-588d-8ecf-ea5b6735aaa5");
        private static readonly Guid IidAsyncInfo = new("00000036-0000-0000-c000-000000000046");

        [DllImport("combase.dll", PreserveSig = true)]
        private static extern int RoInitialize(int initType);

        [DllImport("combase.dll", PreserveSig = true)]
        private static extern void RoUninitialize();

        [DllImport("combase.dll", PreserveSig = true)]
        private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

        [DllImport("combase.dll", PreserveSig = true, CharSet = CharSet.Unicode)]
        private static extern int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);

        [DllImport("combase.dll", PreserveSig = true)]
        private static extern int WindowsDeleteString(IntPtr hstring);

        [DllImport("combase.dll", PreserveSig = true)]
        private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnGetPtr(IntPtr self, out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnGetInt(IntPtr self, out int value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnGetInt64(IntPtr self, out long value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnAsyncClose(IntPtr self);

        public static SmtcMediaSnapshot? TryQueryCurrentSession(
            int timeoutMs,
            Func<DateTime> utcNow,
            CancellationToken ct)
        {
            if (!OperatingSystem.IsWindows())
                return null;

            int roHr;
            try
            {
                roHr = RoInitialize(RoInitMultithreaded);
            }
            catch
            {
                return null;
            }

            if (roHr < 0 && roHr != RpcEChangedMode)
                return null;

            try
            {
                return QueryInternal(timeoutMs, utcNow, ct);
            }
            catch
            {
                return null;
            }
            finally
            {
                if (roHr >= 0)
                {
                    try { RoUninitialize(); } catch { }
                }
            }
        }

        private static SmtcMediaSnapshot? QueryInternal(
            int timeoutMs,
            Func<DateTime> utcNow,
            CancellationToken ct)
        {
            long deadline = Environment.TickCount64 + timeoutMs;

            IntPtr statics = IntPtr.Zero;
            IntPtr mgrAsyncOp = IntPtr.Zero;
            IntPtr mgrRaw = IntPtr.Zero;
            IntPtr mgr = IntPtr.Zero;
            IntPtr sessionRaw = IntPtr.Zero;
            IntPtr session = IntPtr.Zero;
            IntPtr playbackInfoRaw = IntPtr.Zero;
            IntPtr playbackInfo = IntPtr.Zero;
            IntPtr timelineRaw = IntPtr.Zero;
            IntPtr timeline = IntPtr.Zero;
            IntPtr mediaAsyncOp = IntPtr.Zero;
            IntPtr mediaPropsRaw = IntPtr.Zero;
            IntPtr mediaProps = IntPtr.Zero;

            try
            {
                // 1. Acquire SessionManager statics factory & RequestAsync()
                statics = TryGetFactory(SessionManagerRuntimeClass, IidSessionManagerStatics);
                if (statics == IntPtr.Zero) return null;

                if (GetVtbl<FnGetPtr>(statics, 6)(statics, out mgrAsyncOp) < 0 || mgrAsyncOp == IntPtr.Zero)
                    return null;

                if (!WaitAsyncOperation(mgrAsyncOp, deadline, ct, out mgrRaw) || mgrRaw == IntPtr.Zero)
                    return null;

                mgr = TryQueryInterface(mgrRaw, IidSessionManager);
                if (mgr == IntPtr.Zero) return null;

                // 2. GetCurrentSession()
                if (GetVtbl<FnGetPtr>(mgr, 6)(mgr, out sessionRaw) < 0 || sessionRaw == IntPtr.Zero)
                    return null;

                session = TryQueryInterface(sessionRaw, IidSession);
                if (session == IntPtr.Zero) return null;

                // 3. SourceAppUserModelId (slot 6)
                string sourceAppId = string.Empty;
                if (GetVtbl<FnGetPtr>(session, 6)(session, out var appHs) >= 0 && appHs != IntPtr.Zero)
                    sourceAppId = ReadAndDeleteHString(appHs);

                // 4. PlaybackInfo (slot 9 -> get_PlaybackStatus slot 7)
                var playbackStatus = SmtcPlaybackStatus.Closed;
                if (GetVtbl<FnGetPtr>(session, 9)(session, out playbackInfoRaw) >= 0 && playbackInfoRaw != IntPtr.Zero)
                {
                    playbackInfo = TryQueryInterface(playbackInfoRaw, IidPlaybackInfo);
                    if (playbackInfo != IntPtr.Zero
                        && GetVtbl<FnGetInt>(playbackInfo, 7)(playbackInfo, out int statusRaw) >= 0
                        && statusRaw is >= 0 and <= 5)
                    {
                        playbackStatus = (SmtcPlaybackStatus)statusRaw;
                    }
                }

                // 5. TimelineProperties (slot 8 -> StartTime slot 6, EndTime slot 7, Position slot 10)
                TimeSpan position = TimeSpan.Zero;
                TimeSpan duration = TimeSpan.Zero;
                if (GetVtbl<FnGetPtr>(session, 8)(session, out timelineRaw) >= 0 && timelineRaw != IntPtr.Zero)
                {
                    timeline = TryQueryInterface(timelineRaw, IidTimelineProperties);
                    if (timeline != IntPtr.Zero)
                    {
                        long startTicks = 0, endTicks = 0, posTicks = 0;
                        _ = GetVtbl<FnGetInt64>(timeline, 6)(timeline, out startTicks);
                        _ = GetVtbl<FnGetInt64>(timeline, 7)(timeline, out endTicks);
                        _ = GetVtbl<FnGetInt64>(timeline, 10)(timeline, out posTicks);

                        if (endTicks > startTicks)
                            duration = TimeSpan.FromTicks(endTicks - startTicks);
                        if (posTicks > startTicks)
                            position = TimeSpan.FromTicks(posTicks - startTicks);
                    }
                }

                // 6. MediaProperties (slot 7 TryGetMediaPropertiesAsync -> Title slot 6, Artist slot 9, AlbumTitle slot 10)
                string title = string.Empty;
                string artist = string.Empty;
                string albumTitle = string.Empty;
                if (GetVtbl<FnGetPtr>(session, 7)(session, out mediaAsyncOp) >= 0 && mediaAsyncOp != IntPtr.Zero)
                {
                    if (WaitAsyncOperation(mediaAsyncOp, deadline, ct, out mediaPropsRaw) && mediaPropsRaw != IntPtr.Zero)
                    {
                        mediaProps = TryQueryInterface(mediaPropsRaw, IidMediaProperties);
                        if (mediaProps != IntPtr.Zero)
                        {
                            if (GetVtbl<FnGetPtr>(mediaProps, 6)(mediaProps, out var titleHs) >= 0 && titleHs != IntPtr.Zero)
                                title = ReadAndDeleteHString(titleHs);
                            if (GetVtbl<FnGetPtr>(mediaProps, 9)(mediaProps, out var artistHs) >= 0 && artistHs != IntPtr.Zero)
                                artist = ReadAndDeleteHString(artistHs);
                            if (GetVtbl<FnGetPtr>(mediaProps, 10)(mediaProps, out var albumHs) >= 0 && albumHs != IntPtr.Zero)
                                albumTitle = ReadAndDeleteHString(albumHs);
                        }
                    }
                }

                if (playbackStatus == SmtcPlaybackStatus.Closed
                    && string.IsNullOrWhiteSpace(title)
                    && string.IsNullOrWhiteSpace(artist))
                {
                    return null;
                }

                return new SmtcMediaSnapshot(
                    SourceAppId: sourceAppId,
                    Title: title,
                    Artist: artist,
                    AlbumTitle: albumTitle,
                    PlaybackStatus: playbackStatus,
                    Position: position,
                    Duration: duration,
                    ObservedUtc: utcNow());
            }
            finally
            {
                SafeRelease(ref mediaProps);
                SafeRelease(ref mediaPropsRaw);
                SafeCloseAndRelease(ref mediaAsyncOp);
                SafeRelease(ref timeline);
                SafeRelease(ref timelineRaw);
                SafeRelease(ref playbackInfo);
                SafeRelease(ref playbackInfoRaw);
                SafeRelease(ref session);
                SafeRelease(ref sessionRaw);
                SafeRelease(ref mgr);
                SafeRelease(ref mgrRaw);
                SafeCloseAndRelease(ref mgrAsyncOp);
                SafeRelease(ref statics);
            }
        }

        private static bool WaitAsyncOperation(IntPtr asyncOp, long deadlineTickMs, CancellationToken ct, out IntPtr result)
        {
            result = IntPtr.Zero;
            IntPtr asyncInfo = TryQueryInterface(asyncOp, IidAsyncInfo);
            if (asyncInfo == IntPtr.Zero)
                return false;

            try
            {
                var getStatus = GetVtbl<FnGetInt>(asyncInfo, 7);
                int status;
                while (true)
                {
                    if (ct.IsCancellationRequested)
                        return false;
                    if (getStatus(asyncInfo, out status) < 0)
                        return false;
                    if (status != 0) // 0 = Started, 1 = Completed, 2 = Canceled, 3 = Error
                        break;
                    if (Environment.TickCount64 > deadlineTickMs)
                        return false;
                    Thread.Sleep(5);
                }

                if (status != 1)
                    return false;

                return GetVtbl<FnGetPtr>(asyncOp, 8)(asyncOp, out result) >= 0 && result != IntPtr.Zero;
            }
            finally
            {
                SafeRelease(ref asyncInfo);
            }
        }

        private static T GetVtbl<T>(IntPtr obj, int slot) where T : Delegate
        {
            var vtbl = Marshal.ReadIntPtr(obj);
            var fnPtr = Marshal.ReadIntPtr(vtbl, slot * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer<T>(fnPtr);
        }

        private static IntPtr TryGetFactory(string runtimeClass, Guid iid)
        {
            if (WindowsCreateString(runtimeClass, (uint)runtimeClass.Length, out var hs) < 0 || hs == IntPtr.Zero)
                return IntPtr.Zero;
            try
            {
                var g = iid;
                return RoGetActivationFactory(hs, ref g, out var factory) >= 0 ? factory : IntPtr.Zero;
            }
            finally
            {
                WindowsDeleteString(hs);
            }
        }

        private static IntPtr TryQueryInterface(IntPtr obj, Guid iid)
        {
            if (obj == IntPtr.Zero) return IntPtr.Zero;
            var g = iid;
            return Marshal.QueryInterface(obj, in g, out var res) == 0 ? res : IntPtr.Zero;
        }

        private static string ReadAndDeleteHString(IntPtr hstr)
        {
            if (hstr == IntPtr.Zero) return string.Empty;
            try
            {
                var ptr = WindowsGetStringRawBuffer(hstr, out var len);
                return ptr == IntPtr.Zero || len == 0
                    ? string.Empty
                    : Marshal.PtrToStringUni(ptr, (int)len) ?? string.Empty;
            }
            finally
            {
                WindowsDeleteString(hstr);
            }
        }

        private static void SafeRelease(ref IntPtr ptr)
        {
            if (ptr != IntPtr.Zero)
            {
                Marshal.Release(ptr);
                ptr = IntPtr.Zero;
            }
        }

        private static void SafeCloseAndRelease(ref IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return;
            try
            {
                var g = IidAsyncInfo;
                if (Marshal.QueryInterface(ptr, in g, out var asyncInfo) == 0 && asyncInfo != IntPtr.Zero)
                {
                    try { _ = GetVtbl<FnAsyncClose>(asyncInfo, 10)(asyncInfo); }
                    finally { Marshal.Release(asyncInfo); }
                }
            }
            catch
            {
            }
            Marshal.Release(ptr);
            ptr = IntPtr.Zero;
        }
    }
}
