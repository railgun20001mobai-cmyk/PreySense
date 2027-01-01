using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using PreySense.Core.Configuration;
using PreySense.Core.Services;
using PreySense.Frontend.ViewModels;
using PreySense.Mode;

namespace PreySense.Tests;

[TestClass]
[DoNotParallelize]
public class OemConsoleModeSyncTests
{
    [TestMethod]
    public void StartupFollowsFirmwareModeWhenOemConsoleAlreadySwitchedIt() => RunOnSta(async () =>
    {
        var store = ConfigurationService.Instance;
        var original = store.GetCurrent();
        try
        {
            SetSavedAcPreference(store, 4);
            var hw = new OemHardware(PowerSourceKind.Ac) { FirmwareMode = 0x05 };
            using var vm = new MainViewModel(hw);
            vm.OemAppRunningProbe = () => true;
            Assert.AreEqual((byte)4, vm.ActivePowerMode, "Saved AC preference paints first.");

            await vm.RestoreSessionSettingsAsync("startup");

            Assert.AreEqual((byte)0x05, vm.ActivePowerMode,
                "PreySense must follow the firmware mode the OEM console set with the chassis key.");
            Assert.AreEqual((byte)0x05, hw.FirmwareMode);
            Assert.IsEmpty(hw.ModeWrites, "The live firmware mode must not be rewritten during restore.");
            Assert.AreEqual(ProfileManager.SourceProfileIndex(0x05), vm.AcPowerModeIndex,
                "The remembered AC preference follows the adopted mode.");
            Assert.AreEqual((byte)5, store.GetCurrent().Session.AcPowerMode);
            await Task.Delay(250); // Let the fire-and-forget adopted-mode effects finish.
        }
        finally { store.Save(original); }
    });

    [TestMethod]
    public void StartupAppliesSavedPreferenceWhenOemConsoleIsNotRunning() => RunOnSta(async () =>
    {
        var store = ConfigurationService.Instance;
        var original = store.GetCurrent();
        try
        {
            SetSavedAcPreference(store, 4);
            var hw = new OemHardware(PowerSourceKind.Ac) { FirmwareMode = 0x05 };
            using var vm = new MainViewModel(hw);
            vm.OemAppRunningProbe = () => false;

            await vm.RestoreSessionSettingsAsync("startup");

            Assert.AreEqual((byte)4, vm.ActivePowerMode);
            CollectionAssert.Contains(hw.ModeWrites, (byte)4);
            Assert.AreEqual((byte)4, hw.FirmwareMode);
        }
        finally { store.Save(original); }
    });

    [TestMethod]
    public void StartupIgnoresFirmwareModeTheActiveSourceCannotUse() => RunOnSta(async () =>
    {
        var store = ConfigurationService.Instance;
        var original = store.GetCurrent();
        try
        {
            SetSavedAcPreference(store, 4);
            var hw = new OemHardware(PowerSourceKind.Ac) { FirmwareMode = 0x06 }; // Eco is battery-only.
            using var vm = new MainViewModel(hw);
            vm.OemAppRunningProbe = () => true;

            await vm.RestoreSessionSettingsAsync("startup");

            Assert.AreEqual((byte)4, vm.ActivePowerMode);
            CollectionAssert.Contains(hw.ModeWrites, (byte)4);
        }
        finally { store.Save(original); }
    });

    [TestMethod]
    public void DelayedStartupReconcileAdoptsModeTheOemConsoleAppliedLater() => RunOnSta(async () =>
    {
        var store = ConfigurationService.Instance;
        var original = store.GetCurrent();
        try
        {
            SetSavedAcPreference(store, 4);
            var hw = new OemHardware(PowerSourceKind.Ac) { FirmwareMode = 0x04 };
            using var vm = new MainViewModel(hw);
            vm.OemAppRunningProbe = () => true;
            await vm.RestoreSessionSettingsAsync("startup");
            Assert.AreEqual((byte)4, vm.ActivePowerMode);

            hw.FirmwareMode = 0x05; // The OEM console finishes its own key handling after restore.
            vm.StartupOemReconcileDelay = TimeSpan.FromMilliseconds(20);
            await vm.ReconcileOemModeAfterStartupAsync();

            Assert.AreEqual((byte)0x05, vm.ActivePowerMode);
            Assert.IsEmpty(hw.ModeWrites);
            await Task.Delay(250);
        }
        finally { store.Save(original); }
    });

    [TestMethod]
    public void AdoptOnlyActsWhileOemConsoleRunsAndModeDiffers() => RunOnSta(async () =>
    {
        var store = ConfigurationService.Instance;
        var original = store.GetCurrent();
        try
        {
            SetSavedAcPreference(store, 4);
            var hw = new OemHardware(PowerSourceKind.Ac) { FirmwareMode = 0x05 };
            using var vm = new MainViewModel(hw);
            vm.OemAppRunningProbe = () => false;

            Assert.IsFalse(await vm.TryAdoptOemModeAsync(), "No OEM console, nothing to adopt.");
            Assert.AreEqual((byte)4, vm.ActivePowerMode);

            vm.OemAppRunningProbe = () => true;
            Assert.IsTrue(await vm.TryAdoptOemModeAsync());
            Assert.AreEqual((byte)0x05, vm.ActivePowerMode);
            Assert.IsFalse(await vm.TryAdoptOemModeAsync(), "Already in sync.");
            Assert.IsEmpty(hw.ModeWrites);
            await Task.Delay(250);
        }
        finally { store.Save(original); }
    });

    [TestMethod]
    public void ModeSupportMatchesThePowerSource()
    {
        Assert.IsTrue(MainViewModel.IsModeSupportedForSource(0x00, PowerSourceKind.Ac));
        Assert.IsTrue(MainViewModel.IsModeSupportedForSource(0x05, PowerSourceKind.Ac));
        Assert.IsFalse(MainViewModel.IsModeSupportedForSource(0x06, PowerSourceKind.Ac));

        Assert.IsTrue(MainViewModel.IsModeSupportedForSource(0x01, PowerSourceKind.Battery));
        Assert.IsTrue(MainViewModel.IsModeSupportedForSource(0x06, PowerSourceKind.Battery));
        Assert.IsFalse(MainViewModel.IsModeSupportedForSource(0x04, PowerSourceKind.Battery));
    }

    private static void SetSavedAcPreference(ConfigurationService store, byte mode)
    {
        store.Update(cfg =>
        {
            cfg.Session.AcPowerMode = mode;
            cfg.Session.BatteryPowerMode = 6;
            cfg.Battery.BatteryEnergySaver = false;
            cfg.Games.Enabled = false;
        });
    }

    private static void RunOnSta(Func<Task> body, int timeoutMs = 15000)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var frame = new DispatcherFrame();
            dispatcher.InvokeAsync(async () =>
            {
                try { await body(); }
                catch (Exception ex) { failure = ex; }
                finally { frame.Continue = false; }
            });
            Dispatcher.PushFrame(frame);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.IsTrue(thread.Join(timeoutMs), "STA test timed out.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private sealed class OemHardware(PowerSourceKind source) : MockHardwareService, IHardwareService
    {
        private readonly List<byte> _writes = [];
        public byte[] ModeWrites { get { lock (_writes) return _writes.ToArray(); } }
        public byte FirmwareMode { get; set; } = 0x01;

        public new PowerSourceKind GetPowerSource() => source;
        public new byte CurrentPowerMode => FirmwareMode;
        public bool TryGetLivePowerMode(out byte mode) { mode = FirmwareMode; return true; }

        bool IHardwareService.SetPowerMode(byte mode)
        {
            lock (_writes) _writes.Add(mode);
            FirmwareMode = mode;
            return true;
        }
    }
}
