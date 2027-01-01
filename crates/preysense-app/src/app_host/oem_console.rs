//! Coexistence with the Acer OEM performance console (Predator Sense / Nitro Sense).
//!
//! While the OEM app runs it also reacts to the chassis mode key. The only shared
//! truth between both apps is the firmware mode, so PreySense yields the mode key
//! and mirrors whatever the EC reports: after a key press, during startup restore,
//! and on a periodic poll while the OEM app is present.

use super::*;
use std::sync::mpsc::channel;

/// How often the OEM console process list is checked while it is not running.
pub(super) const OEM_CONSOLE_DETECT_INTERVAL: Duration = Duration::from_secs(10);
/// How often the firmware mode is mirrored while the OEM console is running.
pub(super) const OEM_RUNNING_POLL_INTERVAL: Duration = Duration::from_secs(2);
/// Delayed post-startup pass: the OEM app may apply an early key press asynchronously.
pub(super) const OEM_STARTUP_RECONCILE_DELAY: Duration = Duration::from_secs(4);
/// Acer mode transition window (2000 ms) + 1200 ms for the OEM app to settle.
pub(super) const OEM_KEY_RECHECK_DELAY: Duration = Duration::from_millis(3200);
const OEM_DETECT_CACHE: Duration = Duration::from_secs(5);

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(super) enum OemReadPurpose {
    Poll,
    StartupReconcile,
    KeyRecheck {
        before: PowerMode,
        source: PowerSourceKind,
    },
}

#[derive(Debug, Clone, Copy)]
pub(super) struct OemModeRead {
    pub purpose: OemReadPurpose,
    pub mode: Option<PowerMode>,
}

impl AppRuntimeCore {
    fn oem_probe_running(&self) -> bool {
        #[cfg(test)]
        if let Some(value) = self.oem_test_running {
            return value;
        }
        if self.simulate_mode {
            return false;
        }
        preysense_platform::win32::is_oem_console_running()
    }

    /// Refreshes the cached OEM console detection state. Returns whether it is running.
    pub(super) fn refresh_oem_console_state(&mut self, now: Instant, force: bool) -> bool {
        if !force
            && self
                .oem_console_checked_at
                .is_some_and(|t| now.saturating_duration_since(t) < OEM_DETECT_CACHE)
        {
            return self.oem_console_running;
        }
        let running = self.oem_probe_running();
        if running != self.oem_console_running {
            self.log.logger().info(&format!(
                "OEM performance console {}.",
                if running { "detected" } else { "closed" }
            ));
        }
        self.oem_console_checked_at = Some(now);
        self.oem_console_running = running;
        running
    }

    pub(super) fn oem_console_should_yield(&mut self) -> bool {
        self.refresh_oem_console_state(Instant::now(), false)
    }

    pub(super) fn oem_console_deadline(&self, now: Instant) -> Option<Instant> {
        let mut next: Option<Instant> = None;
        let mut consider = |at: Option<Instant>| {
            if let Some(at) = at
                && next.is_none_or(|cur| at < cur)
            {
                next = Some(at.max(now));
            }
        };
        consider(self.oem_detect_at);
        consider(self.oem_reconcile_at);
        consider(self.oem_key_recheck_at);
        if self.oem_console_running {
            consider(self.oem_poll_at);
        }
        next
    }

    fn request_oem_mode_read(&mut self, purpose: OemReadPurpose) {
        if self.oem_read_rx.is_some() {
            if let OemReadPurpose::KeyRecheck { before, source } = purpose {
                self.oem_key_recheck = Some((before, source));
                self.oem_key_recheck_at = Some(Instant::now() + Duration::from_millis(300));
            }
            return;
        }
        match &mut self.backend {
            HardwareBackendSlot::Simulator(sim) => {
                let (tx, rx) = channel();
                let _ = tx.send(OemModeRead {
                    purpose,
                    mode: Some(sim.power_mode),
                });
                self.oem_read_rx = Some(rx);
            }
            HardwareBackendSlot::Production { runtime, .. } => {
                self.oem_read_rx = Some(runtime.query(move |rt| {
                    let mode = rt.coordinator_mut().backend_mut().read_power_mode().ok();
                    OemModeRead { purpose, mode }
                }));
            }
        }
    }

    pub(super) fn poll_oem_console(&mut self, now: Instant) {
        if self.simulate_mode && {
            #[cfg(test)]
            {
                self.oem_test_running.is_none()
            }
            #[cfg(not(test))]
            {
                true
            }
        } {
            return;
        }
        if self.suspended || self.shut_down {
            return;
        }

        if self.oem_reconcile_at.is_some_and(|at| now >= at) {
            self.oem_reconcile_at = None;
            if self.refresh_oem_console_state(now, true) {
                self.request_oem_mode_read(OemReadPurpose::StartupReconcile);
            }
        }
        if self.oem_key_recheck_at.is_some_and(|at| now >= at) {
            self.oem_key_recheck_at = None;
            if let Some((before, source)) = self.oem_key_recheck.take() {
                self.request_oem_mode_read(OemReadPurpose::KeyRecheck { before, source });
            }
        }

        if self.oem_detect_at.is_none_or(|at| now >= at) {
            self.oem_detect_at = Some(now + OEM_CONSOLE_DETECT_INTERVAL);
            let was_running = self.oem_console_running;
            let running = self.refresh_oem_console_state(now, true);
            if running && !was_running {
                self.oem_poll_at = Some(now);
            } else if !running {
                self.oem_poll_at = None;
            }
        }
        if self.oem_console_running
            && self.oem_poll_at.is_some_and(|at| now >= at)
            && self.oem_read_rx.is_none()
        {
            self.oem_poll_at = Some(now + OEM_RUNNING_POLL_INTERVAL);
            self.request_oem_mode_read(OemReadPurpose::Poll);
        }

        let Some(report) = take_ready(&mut self.oem_read_rx) else {
            return;
        };
        self.handle_oem_mode_read(report, now);
    }

    fn handle_oem_mode_read(&mut self, report: OemModeRead, now: Instant) {
        if self.suspended || self.shut_down || self.session_restore_rx.is_some() {
            if let OemReadPurpose::KeyRecheck { before, source } = report.purpose {
                self.oem_key_recheck = Some((before, source));
                self.oem_key_recheck_at = Some(now + Duration::from_millis(300));
            }
            return;
        }
        let busy = self.manual_mode_rx.is_some()
            || self.staged_mode.is_some()
            || self.state.mode_scheduler.pending_mode().is_some()
            || self.state.mode_scheduler.in_flight_mode().is_some();
        if busy {
            if let OemReadPurpose::KeyRecheck { before, source } = report.purpose {
                self.oem_key_recheck = Some((before, source));
                self.oem_key_recheck_at = Some(now + Duration::from_millis(300));
            }
            return;
        }
        let Some(actual) = report.mode else {
            return;
        };
        let source = self.live_mode_power_source();
        match report.purpose {
            OemReadPurpose::Poll | OemReadPurpose::StartupReconcile => {
                self.adopt_oem_firmware_mode(actual, source);
            }
            OemReadPurpose::KeyRecheck {
                before,
                source: key_source,
            } => {
                if key_source != source {
                    return;
                }
                if actual == before {
                    // The OEM app did not act on the key (not running, suspended, or its
                    // key behaviour ignores it); step in so the key never goes dead.
                    let behavior = self.store.read(|cfg| cfg.general.mode_key_behavior);
                    let mut previous = self.mode_key_previous_mode;
                    let target = next_mode_for_behavior(
                        before,
                        source,
                        &self.supported_modes,
                        behavior,
                        &mut previous,
                    );
                    if target != before {
                        self.pending_tuning = None;
                        self.request_manual_mode(target, source);
                    }
                } else {
                    self.adopt_oem_firmware_mode(actual, source);
                }
            }
        }
    }

    /// Mirrors a firmware mode applied by the OEM console without writing the EC.
    fn adopt_oem_firmware_mode(&mut self, mode: PowerMode, source: PowerSourceKind) {
        if source == PowerSourceKind::Unknown
            || !self.supported_modes.contains(&mode)
            || !mode.allowed_on(source)
        {
            return;
        }
        if self.state.active_mode == mode {
            return;
        }
        if self.manual_mode_rx.is_some()
            || self.staged_mode.is_some()
            || self.session_restore_rx.is_some()
        {
            return;
        }
        self.log.logger().info(&format!(
            "OEM console mode {mode:?} differs from PreySense {:?}; adopting the firmware mode.",
            self.state.active_mode
        ));
        self.mode_key_previous_mode = None;
        self.tuning_selected_mode = None;
        self.state.active_mode = mode;
        self.state.dashboard_model.active_mode = mode;
        self.save_mode_preference(source, mode, true);
        if self.game_session.is_active() {
            self.persist_active_game_mode(mode);
            if let Some(tuning) = self.current_game_tuning()
                && tuning.enabled
            {
                let _ = self.apply_session_tuning_after_mode_switch(tuning);
            }
        } else {
            self.apply_saved_mode_tuning(mode);
            self.apply_effective_fan_profile();
        }
        self.refresh_available_modes(source);
        self.refresh_stale_tuning_workspace();
        self.show_mode_toast(mode);
        self.sync_open_window_snapshots(WindowSurfaceId::Dashboard);
        self.persist_state();
    }
}
