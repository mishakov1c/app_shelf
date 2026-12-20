// SPDX-License-Identifier: GPL-3.0-only
using System;
using Microsoft.Win32;

namespace AppShelf
{
    public sealed partial class MainWindow
    {
        private Shopping.PersonalWindow shoppingWindow;
        private Shopping.SyncCoordinator shoppingSync;

        partial void UpdateShoppingSync(bool enabled)
        {
            if (!enabled)
            {
                if (shoppingSync != null) shoppingSync.Dispose();
                shoppingSync = null;
                return;
            }
            if (shoppingSync != null) return;
            string profile = ConfigStore.DirectoryPath;
            shoppingSync = new Shopping.SyncCoordinator(new Shopping.PersonalLists(profile),
                Shopping.ShoppingConnection.Capture, () => ConfigStore.DirectoryPath == profile);
            shoppingSync.Request();
        }

        partial void ShowShoppingLists()
        {
            if (!_config.ShowShoppingLists) return;
            UpdateShoppingSync(true);
            if (shoppingWindow != null) { shoppingWindow.Activate(); return; }
            bool light = false;
            try
            {
                object mode = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", null);
                light = mode is int && (int)mode != 0;
            }
            catch (Exception) { }
            Action<System.Windows.Window> prepare = dialog =>
                FluentUi.PrepareWindow(dialog, !light && !System.Windows.SystemParameters.HighContrast, false);
            var shared = new Shopping.SharedShoppingUi {
                Configure = owner => new Shopping.PairCheckDialog(owner, UiLanguage.T("ru", "en") == "en", prepare).ShowDialog()
            };
            shoppingWindow = new Shopping.PersonalWindow(ConfigStore.DirectoryPath,
                UiLanguage.T("ru", "en") == "en", light, null, Shopping.ShoppingConnection.Capture, shoppingSync, owner => ShowCloudConnection(owner), ShoppingProviderDisplay,
                prepare, shared) { Owner = this };
            shoppingWindow.Closed += delegate { shoppingWindow = null; };
            shoppingWindow.Show();
        }

        private static string ShoppingProviderDisplay()
        {
            try
            {
                var cloud = ReminderSyncSettings.Load();
                if (cloud == null || !cloud.IsConfigured) return null;
                if (cloud.Provider == "yandex") return UiLanguage.T("Яндекс Диск", "Yandex Disk");
                return (cloud.FolderUrl ?? "").IndexOf("webdav.cloud.mail.ru", StringComparison.OrdinalIgnoreCase) >= 0
                    ? UiLanguage.T("Облако Mail.ru", "Mail.ru Cloud") : "WebDAV";
            }
            catch (Exception) { return null; }
        }

        partial void CloseShoppingLists() { if (shoppingWindow != null) shoppingWindow.Close(); }
    }
}
