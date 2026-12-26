using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

namespace Bwc.Scm.TestService;

internal static class Program
{
    private const uint ErrorInvalidParameter = 87;
    private const uint ErrorFailedServiceControllerConnect = 1063;
    private const uint ErrorServiceSpecificError = 1066;
    private const uint ErrorExceptionInService = 1064;

    private static readonly ServiceMainCallback ServiceMainEntry = ServiceMain;
    private static readonly HandlerExCallback HandlerEntry = Handler;
    private static Configuration? _configuration;
    private static TestService? _service;
    private static int _exitCode;

    private static int Main(string[] args)
    {
        if (!Configuration.TryParse(args, out Configuration? configuration))
        {
            return (int)ErrorInvalidParameter;
        }

        _configuration = configuration;
        var table = new[]
        {
            new ServiceTableEntry { ServiceName = configuration.ServiceName, ServiceProc = ServiceMainEntry },
            new ServiceTableEntry { ServiceName = null, ServiceProc = null },
        };

        if (!NativeMethods.StartServiceCtrlDispatcher(table))
        {
            int error = Marshal.GetLastWin32Error();
            return error == 0 ? (int)ErrorFailedServiceControllerConnect : error;
        }

        return Volatile.Read(ref _exitCode);
    }

    private static void ServiceMain(uint argumentCount, IntPtr arguments)
    {
        _ = argumentCount;
        _ = arguments;

        try
        {
            Configuration? configuration = _configuration;
            if (configuration is null)
            {
                SetExitCode(ErrorInvalidParameter);
                return;
            }

            var service = new TestService(configuration);
            _service = service;
            service.Run();
        }
#pragma warning disable CA1031 // A managed exception must not cross the native ServiceMain callback boundary.
        catch (Exception)
#pragma warning restore CA1031
        {
            _service?.Fail(ErrorExceptionInService);
            SetExitCode(ErrorExceptionInService);
        }
    }

    private static uint Handler(uint control, uint eventType, IntPtr eventData, IntPtr context)
    {
        _ = eventType;
        _ = eventData;
        _ = context;

        try
        {
            return _service?.HandleControl(control) ?? ErrorInvalidParameter;
        }
#pragma warning disable CA1031 // A managed exception must not cross the native control-handler callback boundary.
        catch (Exception)
#pragma warning restore CA1031
        {
            _service?.Fail(ErrorExceptionInService);
            SetExitCode(ErrorExceptionInService);
            return ErrorExceptionInService;
        }
    }

    private static void SetExitCode(uint error)
    {
        _ = Interlocked.CompareExchange(ref _exitCode, checked((int)error), 0);
    }

    private enum HangTarget
    {
        None,
        Start,
        Stop,
        Pause,
        Continue,
    }

    private sealed record Configuration(
        string ServiceName,
        uint StartDelayMs,
        uint StopDelayMs,
        uint PauseDelayMs,
        uint WaitHintMs,
        uint StartError,
        uint StartExitCode,
        HangTarget HangOn,
        bool AcceptsPauseContinue,
        uint ReportDelayMs,
        bool FixedCheckpoint)
    {
        private const uint MaxDelayMs = 2000;
        private const uint MinWaitHintMs = 100;
        private const uint MaxWaitHintMs = 10000;

        public static bool TryParse(string[] args, [NotNullWhen(true)] out Configuration? configuration)
        {
            string? serviceName = null;
            uint startMs = 0;
            uint stopMs = 0;
            uint pauseMs = 0;
            uint waitHintMs = 1000;
            uint startError = 0;
            uint startExitCode = 0;
            bool acceptsPauseContinue = true;
            uint reportDelayMs = 0;
            bool fixedCheckpoint = false;
            HangTarget hangOn = HangTarget.None;
            var seen = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < args.Length; i++)
            {
                string option = args[i];
                if (option is "--no-pause" or "--fixed-checkpoint")
                {
                    if (!seen.Add(option))
                    {
                        configuration = null;
                        return false;
                    }

                    acceptsPauseContinue &= option != "--no-pause";
                    fixedCheckpoint |= option == "--fixed-checkpoint";
                    continue;
                }

                if (!seen.Add(option) || i + 1 >= args.Length)
                {
                    configuration = null;
                    return false;
                }

                string value = args[++i];
                switch (option)
                {
                    case "--service-name":
                        serviceName = value;
                        break;
                    case "--start-ms":
                        if (!TryParseBoundedNumber(value, MaxDelayMs, out startMs))
                        {
                            configuration = null;
                            return false;
                        }

                        break;
                    case "--stop-ms":
                        if (!TryParseBoundedNumber(value, MaxDelayMs, out stopMs))
                        {
                            configuration = null;
                            return false;
                        }

                        break;
                    case "--pause-ms":
                        if (!TryParseBoundedNumber(value, MaxDelayMs, out pauseMs))
                        {
                            configuration = null;
                            return false;
                        }

                        break;
                    case "--wait-hint-ms":
                        if (!TryParseBoundedNumber(value, MaxWaitHintMs, out waitHintMs)
                            || waitHintMs is not 0 and < MinWaitHintMs)
                        {
                            configuration = null;
                            return false;
                        }

                        break;
                    case "--report-delay-ms":
                        if (!TryParseBoundedNumber(value, MaxDelayMs, out reportDelayMs))
                        {
                            configuration = null;
                            return false;
                        }

                        break;
                    case "--start-error":
                        if (!TryParseNumber(value, out startError))
                        {
                            configuration = null;
                            return false;
                        }

                        break;
                    case "--start-exit-code":
                        if (!TryParseNumber(value, out startExitCode))
                        {
                            configuration = null;
                            return false;
                        }

                        break;
                    case "--hang-on":
                        if (!TryParseHangTarget(value, out hangOn))
                        {
                            configuration = null;
                            return false;
                        }

                        break;
                    default:
                        configuration = null;
                        return false;
                }
            }

            if (!IsTestServiceName(serviceName))
            {
                configuration = null;
                return false;
            }

            configuration = new Configuration(
                serviceName!,
                startMs,
                stopMs,
                pauseMs,
                waitHintMs,
                startError,
                startExitCode,
                hangOn,
                acceptsPauseContinue,
                reportDelayMs,
                fixedCheckpoint);
            return true;
        }

        private static bool TryParseBoundedNumber(string value, uint maximum, out uint result)
        {
            return TryParseNumber(value, out result) && result <= maximum;
        }

        private static bool TryParseNumber(string value, out uint result)
        {
            return uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result);
        }

        private static bool IsTestServiceName(string? value)
        {
            if (value is null
                || value.Length is < 34 or > 256
                || !value.StartsWith("BwcE2E-", StringComparison.Ordinal))
            {
                return false;
            }

            for (int i = 7; i < 15; i++)
            {
                if (!IsAsciiDigit(value[i]))
                {
                    return false;
                }
            }

            if (value[15] != 'T')
            {
                return false;
            }

            for (int i = 16; i < 22; i++)
            {
                if (!IsAsciiDigit(value[i]))
                {
                    return false;
                }
            }

            if (value[22] != 'Z' || value[23] != '-')
            {
                return false;
            }

            for (int i = 24; i < 32; i++)
            {
                char character = value[i];
                if (!IsAsciiDigit(character) && character is not (>= 'a' and <= 'f'))
                {
                    return false;
                }
            }

            if (value[32] != '-')
            {
                return false;
            }

            for (int i = 33; i < value.Length; i++)
            {
                if (!IsAsciiDigit(value[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsAsciiDigit(char value)
        {
            return value is >= '0' and <= '9';
        }

        private static bool TryParseHangTarget(string value, out HangTarget target)
        {
            target = value switch
            {
                "start" => HangTarget.Start,
                "stop" => HangTarget.Stop,
                "pause" => HangTarget.Pause,
                "continue" => HangTarget.Continue,
                _ => HangTarget.None,
            };
            return target != HangTarget.None;
        }
    }

    private sealed class TestService(Configuration configuration)
    {
        private const uint ServiceControlStop = 1;
        private const uint ServiceControlPause = 2;
        private const uint ServiceControlContinue = 3;
        private const uint ServiceControlInterrogate = 4;
        private const uint ErrorInvalidServiceControl = 1052;
        private const uint ErrorServiceCannotAcceptControl = 1061;
        private const uint ErrorNotEnoughMemory = 8;

        private const uint ServiceWin32OwnProcess = 0x10;
        private const uint ServiceStopped = 1;
        private const uint ServiceStartPending = 2;
        private const uint ServiceStopPending = 3;
        private const uint ServiceRunning = 4;
        private const uint ServiceContinuePending = 5;
        private const uint ServicePausePending = 6;
        private const uint ServicePaused = 7;
        private const uint ServiceAcceptStop = 0x1;
        private const uint ServiceAcceptPauseContinue = 0x2;

        private readonly object _gate = new();
        private IntPtr _statusHandle;
        private uint _currentState;
        private uint _checkpoint;
        private int _transitionVersion;
        private bool _stopped;

        public void Run()
        {
            _statusHandle = NativeMethods.RegisterServiceCtrlHandlerEx(
                configuration.ServiceName,
                HandlerEntry,
                IntPtr.Zero);
            if (_statusHandle == IntPtr.Zero)
            {
                SetExitCode(GetLastErrorOrInvalidParameter());
                return;
            }

            lock (_gate)
            {
                _currentState = ServiceStartPending;
                _checkpoint = 1;
                if (!ReportStatusLocked(ServiceStartPending, 0, 0, _checkpoint))
                {
                    return;
                }
            }

            if (configuration.StartError != 0 || configuration.StartExitCode != 0)
            {
                uint win32ExitCode = configuration.StartError;
                if (win32ExitCode == 0 && configuration.StartExitCode != 0)
                {
                    win32ExitCode = ErrorServiceSpecificError;
                }

                _ = ReportStopped(win32ExitCode, configuration.StartExitCode);
                return;
            }

            if (configuration.HangOn == HangTarget.Start)
            {
                WaitForStop();
                return;
            }

            if (!RunStartDelay())
            {
                return;
            }

            lock (_gate)
            {
                _currentState = ServiceRunning;
                _checkpoint = 0;
                if (!ReportStatusLocked(ServiceRunning, 0, 0, 0))
                {
                    return;
                }
            }

            WaitForStop();
        }

        public uint HandleControl(uint control)
        {
            if (control == ServiceControlInterrogate)
            {
                lock (_gate)
                {
                    return ReportCurrentStatusLocked() ? 0 : GetLastErrorOrInvalidParameter();
                }
            }

            lock (_gate)
            {
                if (_stopped)
                {
                    return ErrorServiceCannotAcceptControl;
                }

                if ((control is ServiceControlPause or ServiceControlContinue) && !configuration.AcceptsPauseContinue)
                {
                    return ErrorInvalidServiceControl;
                }

                if (control == ServiceControlStop)
                {
                    return BeginStopLocked();
                }

                if (control == ServiceControlPause && _currentState == ServiceRunning)
                {
                    return BeginTransitionLocked(
                        ServicePausePending,
                        ServicePaused,
                        configuration.PauseDelayMs,
                        HangTarget.Pause);
                }

                if (control == ServiceControlContinue && _currentState == ServicePaused)
                {
                    return BeginTransitionLocked(
                        ServiceContinuePending,
                        ServiceRunning,
                        configuration.PauseDelayMs,
                        HangTarget.Continue);
                }

                return _currentState is ServiceStartPending or ServiceStopPending or ServicePausePending or ServiceContinuePending
                    ? ErrorServiceCannotAcceptControl
                    : ErrorInvalidServiceControl;
            }
        }

        public void Fail(uint error)
        {
            _ = ReportStopped(error, 0);
        }

        private bool RunStartDelay()
        {
            uint remaining = configuration.StartDelayMs;
            while (remaining > 0)
            {
                uint interval = Math.Min(remaining, CheckpointIntervalMs());
                Thread.Sleep(checked((int)interval));
                remaining -= interval;

                lock (_gate)
                {
                    if (_stopped)
                    {
                        return false;
                    }

                    _checkpoint++;
                    if (!ReportStatusLocked(ServiceStartPending, 0, 0, _checkpoint))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private uint BeginStopLocked()
        {
            if (_currentState == ServiceStopPending)
            {
                return ErrorServiceCannotAcceptControl;
            }

            return BeginTransitionLocked(
                ServiceStopPending,
                ServiceStopped,
                configuration.StopDelayMs,
                HangTarget.Stop);
        }

        private uint BeginTransitionLocked(uint pendingState, uint finalState, uint delayMs, HangTarget target)
        {
            _transitionVersion++;
            bool hangs = configuration.HangOn == target;
            if (configuration.ReportDelayMs == 0)
            {
                if (!ReportPendingLocked(pendingState))
                {
                    return GetLastErrorOrInvalidParameter();
                }

                if (hangs)
                {
                    return 0;
                }
            }

            return QueueTransitionLocked(_transitionVersion, pendingState, finalState, delayMs, hangs);
        }

        private bool ReportPendingLocked(uint pendingState)
        {
            _currentState = pendingState;
            _checkpoint = 1;
            return ReportStatusLocked(pendingState, 0, 0, _checkpoint);
        }

        private uint QueueTransitionLocked(
            int version,
            uint pendingState,
            uint finalState,
            uint delayMs,
            bool hangs)
        {
            var work = new TransitionWork(this, version, pendingState, finalState, delayMs, hangs);
            if (ThreadPool.QueueUserWorkItem(static state =>
                {
                    var transition = (TransitionWork)state!;
                    try
                    {
                        transition.Service.RunTransition(transition);
                    }
#pragma warning disable CA1031 // A managed exception must not cross a thread-pool transition boundary.
                    catch (Exception)
#pragma warning restore CA1031
                    {
                        transition.Service.Fail(ErrorExceptionInService);
                    }
                }, work))
            {
                return 0;
            }

            _currentState = ServiceStopped;
            _stopped = true;
            SetExitCode(ErrorNotEnoughMemory);
            _ = ReportStatusLocked(ServiceStopped, ErrorNotEnoughMemory, 0, 0);
            Monitor.PulseAll(_gate);
            return ErrorNotEnoughMemory;
        }

        private void RunTransition(TransitionWork transition)
        {
            if (configuration.ReportDelayMs > 0)
            {
                // The control handler has returned. Until now the SCM still shows the old state.
                Thread.Sleep(checked((int)configuration.ReportDelayMs));
                lock (_gate)
                {
                    if (_stopped
                        || transition.Version != _transitionVersion
                        || !ReportPendingLocked(transition.PendingState)
                        || transition.Hangs)
                    {
                        return;
                    }
                }
            }

            uint remaining = transition.DelayMs;
            while (remaining > 0)
            {
                uint interval = Math.Min(remaining, CheckpointIntervalMs());
                Thread.Sleep(checked((int)interval));
                remaining -= interval;

                lock (_gate)
                {
                    if (_stopped || transition.Version != _transitionVersion)
                    {
                        return;
                    }

                    _checkpoint++;
                    if (!ReportStatusLocked(_currentState, 0, 0, _checkpoint))
                    {
                        return;
                    }
                }
            }

            lock (_gate)
            {
                if (_stopped || transition.Version != _transitionVersion)
                {
                    return;
                }

                _currentState = transition.FinalState;
                if (transition.FinalState == ServiceStopped)
                {
                    _stopped = true;
                    _checkpoint = 0;
                    if (ReportStatusLocked(ServiceStopped, 0, 0, 0))
                    {
                        Monitor.PulseAll(_gate);
                    }

                    return;
                }

                _checkpoint = 0;
                _ = ReportStatusLocked(transition.FinalState, 0, 0, 0);
            }
        }

        private uint CheckpointIntervalMs()
        {
            return configuration.WaitHintMs == 0 ? 250 : Math.Min(1000, configuration.WaitHintMs / 4);
        }

        private bool ReportStopped(uint win32ExitCode, uint serviceSpecificExitCode)
        {
            lock (_gate)
            {
                _currentState = ServiceStopped;
                _checkpoint = 0;
                _stopped = true;
                bool reported = ReportStatusLocked(ServiceStopped, win32ExitCode, serviceSpecificExitCode, 0);
                Monitor.PulseAll(_gate);
                return reported;
            }
        }

        private bool ReportCurrentStatusLocked()
        {
            return ReportStatusLocked(
                _currentState,
                0,
                0,
                _checkpoint);
        }

        private bool ReportStatusLocked(
            uint state,
            uint win32ExitCode,
            uint serviceSpecificExitCode,
            uint checkpoint)
        {
            if (_statusHandle == IntPtr.Zero)
            {
                return false;
            }

            var status = new ServiceStatus
            {
                ServiceType = ServiceWin32OwnProcess,
                CurrentState = state,
                ControlsAccepted = AcceptedControlsFor(state),
                Win32ExitCode = win32ExitCode,
                ServiceSpecificExitCode = serviceSpecificExitCode,
                CheckPoint = configuration.FixedCheckpoint ? 0 : checkpoint,
                WaitHint = state is ServiceStartPending or ServiceStopPending or ServicePausePending or ServiceContinuePending
                    ? configuration.WaitHintMs
                    : 0,
            };

            if (NativeMethods.SetServiceStatus(_statusHandle, ref status))
            {
                return true;
            }

            SetExitCode(GetLastErrorOrInvalidParameter());
            _stopped = true;
            Monitor.PulseAll(_gate);
            return false;
        }

        private uint AcceptedControlsFor(uint state)
        {
            return state switch
            {
                ServiceRunning => ServiceAcceptStop | (configuration.AcceptsPauseContinue ? ServiceAcceptPauseContinue : 0),
                ServicePaused => ServiceAcceptStop | (configuration.AcceptsPauseContinue ? ServiceAcceptPauseContinue : 0),
                ServicePausePending or ServiceContinuePending => ServiceAcceptStop,
                _ => 0,
            };
        }

        private void WaitForStop()
        {
            lock (_gate)
            {
                while (!_stopped)
                {
                    Monitor.Wait(_gate);
                }
            }
        }

        private static uint GetLastErrorOrInvalidParameter()
        {
            int error = Marshal.GetLastWin32Error();
            return error == 0 ? ErrorInvalidParameter : checked((uint)error);
        }

        private sealed record TransitionWork(
            TestService Service,
            int Version,
            uint PendingState,
            uint FinalState,
            uint DelayMs,
            bool Hangs);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ServiceTableEntry
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? ServiceName;

        [MarshalAs(UnmanagedType.FunctionPtr)]
        public ServiceMainCallback? ServiceProc;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void ServiceMainCallback(uint argumentCount, IntPtr arguments);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint HandlerExCallback(uint control, uint eventType, IntPtr eventData, IntPtr context);

#pragma warning disable SYSLIB1054 // The native service table stores managed callback delegates.
    private static class NativeMethods
    {
        [DllImport("advapi32.dll", EntryPoint = "StartServiceCtrlDispatcherW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool StartServiceCtrlDispatcher([In] ServiceTableEntry[] serviceTable);

        [DllImport("advapi32.dll", EntryPoint = "RegisterServiceCtrlHandlerExW", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr RegisterServiceCtrlHandlerEx(
            [MarshalAs(UnmanagedType.LPWStr)] string serviceName,
            HandlerExCallback handler,
            IntPtr context);

        [DllImport("advapi32.dll", EntryPoint = "SetServiceStatus", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetServiceStatus(IntPtr serviceStatusHandle, ref ServiceStatus serviceStatus);
    }
#pragma warning restore SYSLIB1054
}
