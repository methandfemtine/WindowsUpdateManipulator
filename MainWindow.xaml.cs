using System;
using System.Diagnostics;
using System.Security.Principal;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace UpdateManipulator
{
    public partial class MainWindow : Window
    {
        private const string ServiceName = "wuauserv";
        private const string ServiceRegistryPath = @"SYSTEM\CurrentControlSet\Services\wuauserv";
        private const string WindowsUpdatePolicyPath = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
        private const string UpdateUxSettingsPath = @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings";
        private const string RecoveryBackupPath = @"SOFTWARE\UpdateManipulator\Backups\wuauserv";
        private const int PauseLimitDays = 7305;

        private static readonly string[] PostponePolicyValues =
        {
            "DeferFeatureUpdates",
            "DeferFeatureUpdatesPeriodInDays",
            "PauseFeatureUpdatesStartTime",
            "DeferQualityUpdates",
            "DeferQualityUpdatesPeriodInDays",
            "PauseQualityUpdatesStartTime"
        };

        private static readonly string[] UxPauseValues =
        {
            "PauseUpdatesStartTime",
            "PauseUpdatesExpiryTime",
            "PauseFeatureUpdatesStartTime",
            "PauseFeatureUpdatesEndTime",
            "PauseQualityUpdatesStartTime",
            "PauseQualityUpdatesEndTime",
            "FlightSettingsMaxPauseDays"
        };

        public MainWindow()
        {
            InitializeComponent();
            RefreshStatus();
        }

        private void DisableService_Click(object sender, RoutedEventArgs e)
        {
            BackupServiceRecoverySettings();
            RunCommand("sc.exe", "stop " + ServiceName);
            RunCommand("sc.exe", "config " + ServiceName + " start= disabled");
            RunCommand("sc.exe", "failure " + ServiceName + " reset= 0 actions= \"\"");
            RunCommand("sc.exe", "failureflag " + ServiceName + " 0");

            ShowRestartNotice("Windows Update service and recovery actions disabled. Restart is recommended.");
            RefreshStatus();
        }

        private void EnableService_Click(object sender, RoutedEventArgs e)
        {
            RunCommand("sc.exe", "config " + ServiceName + " start= demand");
            RestoreServiceRecoverySettings();
            RunCommand("sc.exe", "start " + ServiceName);

            ShowRestartNotice("Windows Update service enabled and recovery actions restored. Restart is recommended.");
            RefreshStatus();
        }

        private void PauseUpdates_Click(object sender, RoutedEventArgs e)
        {
            var now = DateTimeOffset.Now;
            var end = now.AddDays(35);

            using var policy = Registry.LocalMachine.CreateSubKey(WindowsUpdatePolicyPath, true);
            policy.SetValue("PauseFeatureUpdatesStartTime", ToIso(now), RegistryValueKind.String);
            policy.SetValue("PauseQualityUpdatesStartTime", ToIso(now), RegistryValueKind.String);

            using var ux = Registry.LocalMachine.CreateSubKey(UpdateUxSettingsPath, true);
            ux.SetValue("PauseUpdatesStartTime", ToIso(now), RegistryValueKind.String);
            ux.SetValue("PauseUpdatesExpiryTime", ToIso(end), RegistryValueKind.String);
            ux.SetValue("PauseFeatureUpdatesStartTime", ToIso(now), RegistryValueKind.String);
            ux.SetValue("PauseFeatureUpdatesEndTime", ToIso(end), RegistryValueKind.String);
            ux.SetValue("PauseQualityUpdatesStartTime", ToIso(now), RegistryValueKind.String);
            ux.SetValue("PauseQualityUpdatesEndTime", ToIso(end), RegistryValueKind.String);

            ShowRestartNotice("Updates postponed for 35 days.");
            RefreshStatus("Updates paused until " + end.LocalDateTime.ToString("yyyy-MM-dd HH:mm") + ".");
        }

        private void DeferUpdates_Click(object sender, RoutedEventArgs e)
        {
            using var key = Registry.LocalMachine.CreateSubKey(WindowsUpdatePolicyPath, true);
            key.SetValue("DeferFeatureUpdates", 1, RegistryValueKind.DWord);
            key.SetValue("DeferFeatureUpdatesPeriodInDays", 7305, RegistryValueKind.DWord);
            key.SetValue("DeferQualityUpdates", 1, RegistryValueKind.DWord);
            key.SetValue("DeferQualityUpdatesPeriodInDays", 30, RegistryValueKind.DWord);

            ShowRestartNotice("Update deferral policy applied.");
            RefreshStatus("Feature updates deferred for 7305 days. Quality updates deferred for 30 days.");
        }

        private void ClearPostpone_Click(object sender, RoutedEventArgs e)
        {
            DeleteValues(WindowsUpdatePolicyPath, PostponePolicyValues);
            DeleteValues(UpdateUxSettingsPath, UxPauseValues);

            ShowRestartNotice("Postpone settings cleared.");
            RefreshStatus("Postpone settings removed.");
        }

        private void SetPauseLimit_Click(object sender, RoutedEventArgs e)
        {
            using var ux = Registry.LocalMachine.CreateSubKey(UpdateUxSettingsPath, true);
            ux.SetValue("FlightSettingsMaxPauseDays", PauseLimitDays, RegistryValueKind.DWord);

            ShowRestartNotice("Pause dropdown limit set to " + PauseLimitDays + " days.");
            RefreshStatus();
            OpenWindowsUpdateSettings();
        }

        private void ClearPauseLimit_Click(object sender, RoutedEventArgs e)
        {
            DeleteValues(UpdateUxSettingsPath, new[] { "FlightSettingsMaxPauseDays" });

            ShowRestartNotice("Pause dropdown limit cleared.");
            RefreshStatus();
        }

        private void RefreshStatus_Click(object sender, RoutedEventArgs e)
        {
            RefreshStatus("Status refreshed.");
        }

        private void Restart_Click(object sender, RoutedEventArgs e)
        {
            var result = MessageBox.Show(
                "Restart Windows now?",
                "Restart Required",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result != MessageBoxResult.Yes)
            {
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = "shutdown.exe",
                Arguments = "/r /t 0",
                UseShellExecute = true,
                Verb = "runas"
            });
        }

        private static void OpenWindowsUpdateSettings()
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "ms-settings:windowsupdate",
                UseShellExecute = true
            });
        }

        private void WindowSurface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void Minimize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void RefreshStatus(string? lastAction = null)
        {
            var status = QueryServiceState();
            var startup = QueryStartupType();
            var postpone = QueryPostponeStatus();
            var recovery = HasRecoveryBackup() ? "Backed up" : "Default";
            ServiceStatusText.Text = "State: " + status + "  |  Startup: " + startup + "  |  Recovery: " + recovery + "  |  Postpone: " + postpone;
            if (startup.Equals("Disabled", StringComparison.OrdinalIgnoreCase))
            {
                StatusDot.Background = new SolidColorBrush(Color.FromRgb(255, 69, 58));
            }
            else if (status.Equals("Running", StringComparison.OrdinalIgnoreCase))
            {
                StatusDot.Background = new SolidColorBrush(Color.FromRgb(48, 209, 88));
            }
            else
            {
                StatusDot.Background = new SolidColorBrush(Color.FromRgb(255, 159, 10));
            }
        }

        private static void BackupServiceRecoverySettings()
        {
            using var backup = Registry.LocalMachine.CreateSubKey(RecoveryBackupPath, true);
            if (backup.GetValue("BackupCreated") is 1)
            {
                return;
            }

            using var service = Registry.LocalMachine.OpenSubKey(ServiceRegistryPath);
            var failureActions = service?.GetValue("FailureActions") as byte[];
            var failureFlag = service?.GetValue("FailureActionsOnNonCrashFailures");

            backup.SetValue("BackupCreated", 1, RegistryValueKind.DWord);
            backup.SetValue("HadFailureActions", failureActions == null ? 0 : 1, RegistryValueKind.DWord);
            if (failureActions != null)
            {
                backup.SetValue("FailureActions", failureActions, RegistryValueKind.Binary);
            }

            backup.SetValue("HadFailureActionsOnNonCrashFailures", failureFlag == null ? 0 : 1, RegistryValueKind.DWord);
            if (failureFlag != null)
            {
                backup.SetValue("FailureActionsOnNonCrashFailures", failureFlag, RegistryValueKind.DWord);
            }
        }

        private static void RestoreServiceRecoverySettings()
        {
            using var backup = Registry.LocalMachine.OpenSubKey(RecoveryBackupPath, true);
            if (backup?.GetValue("BackupCreated") is not 1)
            {
                return;
            }

            using var service = Registry.LocalMachine.OpenSubKey(ServiceRegistryPath, true);
            if (service == null)
            {
                return;
            }

            if (backup.GetValue("HadFailureActions") is 1 && backup.GetValue("FailureActions") is byte[] failureActions)
            {
                service.SetValue("FailureActions", failureActions, RegistryValueKind.Binary);
            }
            else
            {
                service.DeleteValue("FailureActions", false);
            }

            var recoveryFlag = backup.GetValue("FailureActionsOnNonCrashFailures");
            if (backup.GetValue("HadFailureActionsOnNonCrashFailures") is 1 && recoveryFlag != null)
            {
                service.SetValue("FailureActionsOnNonCrashFailures", recoveryFlag, RegistryValueKind.DWord);
            }
            else
            {
                service.DeleteValue("FailureActionsOnNonCrashFailures", false);
            }

            Registry.LocalMachine.DeleteSubKeyTree(RecoveryBackupPath, false);
        }

        private static bool HasRecoveryBackup()
        {
            using var backup = Registry.LocalMachine.OpenSubKey(RecoveryBackupPath);
            return backup?.GetValue("BackupCreated") is 1;
        }

        private static string QueryPostponeStatus()
        {
            using var policy = Registry.LocalMachine.OpenSubKey(WindowsUpdatePolicyPath);
            using var ux = Registry.LocalMachine.OpenSubKey(UpdateUxSettingsPath);

            var pauseExpiry = ux?.GetValue("PauseUpdatesExpiryTime");
            if (pauseExpiry != null)
            {
                return "Paused until " + pauseExpiry;
            }

            var featureDays = policy?.GetValue("DeferFeatureUpdatesPeriodInDays");
            var qualityDays = policy?.GetValue("DeferQualityUpdatesPeriodInDays");
            var maxPauseDays = ux?.GetValue("FlightSettingsMaxPauseDays");
            if (maxPauseDays != null)
            {
                return "Limit " + maxPauseDays + " days";
            }

            if (featureDays != null || qualityDays != null)
            {
                return "Deferred";
            }

            return "Off";
        }

        private void ShowRestartNotice(string message)
        {
            ShowNotification("UpdateManipulator", message + " Restart when convenient.");
        }

        private static CommandResult RunCommand(string fileName, string arguments)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };

            using var process = Process.Start(startInfo);
            if (process == null)
            {
                return new CommandResult(-1, string.Empty, "Could not start " + fileName + ".");
            }

            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();

            return new CommandResult(process.ExitCode, output.Trim(), error.Trim());
        }

        private static string QueryServiceState()
        {
            var result = RunCommand("sc.exe", "query " + ServiceName);
            foreach (var line in result.Output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith("STATE", StringComparison.OrdinalIgnoreCase))
                {
                    return trimmed.Contains("RUNNING", StringComparison.OrdinalIgnoreCase) ? "Running" : "Stopped";
                }
            }

            return "Unknown";
        }

        private static string QueryStartupType()
        {
            using var key = Registry.LocalMachine.OpenSubKey(ServiceRegistryPath);
            var start = key?.GetValue("Start");

            return start switch
            {
                2 => "Automatic",
                3 => "Manual",
                4 => "Disabled",
                _ => "Unknown"
            };
        }

        private static void DeleteValues(string path, string[] names)
        {
            using var key = Registry.LocalMachine.OpenSubKey(path, true);
            if (key == null)
            {
                return;
            }

            foreach (var name in names)
            {
                key.DeleteValue(name, false);
            }
        }

        private static string ToIso(DateTimeOffset dateTime)
        {
            return dateTime.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ");
        }

        private static void ShowNotification(string title, string message)
        {
            using var icon = new Forms.NotifyIcon
            {
                Icon = System.Drawing.SystemIcons.Information,
                Visible = true,
                BalloonTipTitle = title,
                BalloonTipText = message
            };

            icon.ShowBalloonTip(5000);
        }

        private static bool IsAdministrator()
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }

        private sealed record CommandResult(int ExitCode, string Output, string Error);
    }
}
