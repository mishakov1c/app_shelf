// SPDX-License-Identifier: GPL-3.0-only
using System;
using Microsoft.Win32;

namespace AppShelf
{
    public sealed partial class MainWindow
    {
        private Shopping.PersonalWindow shoppingWindow;

        partial void ShowShoppingLists()
        {
            if (!_config.ShowShoppingLists) return;
            if (shoppingWindow != null) { shoppingWindow.Activate(); return; }
            bool light = false;
            try
            {
                object mode = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", null);
                light = mode is int && (int)mode != 0;
            }
            catch (Exception) { }
            shoppingWindow = new Shopping.PersonalWindow(ConfigStore.DirectoryPath,
                UiLanguage.T("ru", "en") == "en", light, null, Shopping.ShoppingConnection.Capture) { Owner = this };
            shoppingWindow.Closed += delegate { shoppingWindow = null; };
            shoppingWindow.Show();
        }

        partial void CloseShoppingLists() { if (shoppingWindow != null) shoppingWindow.Close(); }
    }
}
