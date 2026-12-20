// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace AppShelf.Shopping
{
    // Isolated test protocol. No access to personal lists, journals or invitations.
    internal sealed class PairCheckDialog : Window
    {
        private readonly TextBox code = new TextBox { FontSize = 16, Padding = new Thickness(7, 4, 7, 4), MinWidth = 154 };
        private readonly TextBox folder = new TextBox { IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent };
        private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 6) };
        private readonly StackPanel products = new StackPanel();
        private readonly Button[] marks = new Button[3];
        private readonly string[] labels;
        private readonly Button start, refresh, generate;
        private readonly bool en;
        private volatile bool closed;
        private bool busy;
        private bool[] previous;
        private readonly string profile;
        private readonly long epoch;

        private string T(string ru, string english) { return en ? english : ru; }

        internal PairCheckDialog(Window owner, bool english, Action<Window> prepare)
        {
            en = english;
            Owner = owner;
            profile = ConfigStore.DirectoryPath;
            lock (ReminderSyncSettings.ConnectionGate) epoch = ReminderSyncSettings.ConnectionEpoch;
            Title = T("Общие · Проверка Mail.ru", "Shared · Mail.ru check");
            Width = 436;
            MaxWidth = SystemParameters.WorkArea.Width;
            MaxHeight = SystemParameters.WorkArea.Height * .92;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Background = owner.Background;
            Foreground = owner.Foreground;
            if (prepare != null) prepare(this);
            var body = new StackPanel { Margin = new Thickness(18) };
            body.Children.Add(new TextBlock { Text = T("Проверка вдвоём", "Check with a partner"), FontSize = 20, FontWeight = FontWeights.SemiBold });
            body.Children.Add(Note(T("Каждый использует свой аккаунт Mail.ru. Владелец создаёт в корне Облака отдельную пустую папку с именем ниже и приглашает второго участника по почте.",
                "Use separate Mail.ru accounts. The owner creates an empty folder at the cloud root with the name below and invites the other participant by email.")));
            var header = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            generate = MakeButton(T("Новый код", "New code"), "Generate", delegate { Generate(); });
            DockPanel.SetDock(generate, Dock.Right);
            header.Children.Add(generate);
            AutomationProperties.SetName(code, T("Код из 12 цифр", "12-digit code"));
            AutomationProperties.SetAutomationId(code, "Shopping.Pair.Code");
            code.VerticalContentAlignment = VerticalAlignment.Center;
            header.Children.Add(code);
            body.Children.Add(header);
            folder.Foreground = Foreground;
            folder.Margin = new Thickness(0, 6, 0, 0);
            folder.GotKeyboardFocus += delegate { folder.SelectAll(); };
            body.Children.Add(folder);
            body.Children.Add(Note(T("Владелец нажимает «Начать проверку». Участник подключает папку в Mail.ru, вводит тот же код и нажимает «Обновить». Код сам по себе доступа не даёт.",
                "The owner selects Start check. The other person connects the folder in Mail.ru, enters the same code and selects Refresh. The code alone does not grant access.")));
            body.Children.Add(Note(T("Записываются только тестовые файлы. Отметки одноразовые. После проверки папку можно удалить вручную.",
                "Only test files are written. Each item can be marked once. Remove the test folder manually afterwards.")));
            var actions = new WrapPanel();
            start = MakeButton(T("Начать проверку", "Start check"), "Start", () => Execute(PairCheck.Operation.Start));
            refresh = MakeButton(T("Обновить", "Refresh"), "Refresh", () => Execute(PairCheck.Operation.Refresh));
            actions.Children.Add(start); actions.Children.Add(refresh);
            body.Children.Add(actions);
            labels = new[] { T("Яйца", "Eggs"), T("Молоко", "Milk"), T("Хлеб", "Bread") };
            for (int i = 0; i < labels.Length; i++)
            {
                var op = (PairCheck.Operation)((int)PairCheck.Operation.Egg + i);
                marks[i] = MakeButton(labels[i], op.ToString(), () => Execute(op));
                products.Children.Add(marks[i]);
            }
            AutomationProperties.SetAutomationId(status, "Shopping.Pair.Status");
            body.Children.Add(status);
            body.Children.Add(products);
            var close = MakeButton(T("Закрыть", "Close"), "Close", Close);
            close.HorizontalAlignment = HorizontalAlignment.Right;
            close.IsCancel = true;
            body.Children.Add(close);
            Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Closed += delegate { closed = true; };
            code.TextChanged += delegate { previous = null; ResetView(); };
            Generate();
        }

        private TextBlock Note(string text)
        {
            return new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 4) };
        }

        private static Button MakeButton(string name, string id, Action click)
        {
            var button = new Button { Content = name, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(3, 3, 3, 3) };
            AutomationProperties.SetAutomationId(button, "Shopping.Pair." + id);
            button.Click += delegate { click(); };
            return button;
        }

        private void Generate()
        {
            var bytes = Guid.NewGuid().ToByteArray();
            code.Text = (BitConverter.ToUInt64(bytes, 0) % 1000000000000UL).ToString("D12", CultureInfo.InvariantCulture);
        }

        private void ResetView()
        {
            products.Visibility = Visibility.Collapsed;
            bool ok = PairCheck.Valid(code.Text);
            start.IsEnabled = refresh.IsEnabled = ok && !busy;
            folder.Text = ok ? "AS-Test-" + code.Text : "";
            status.Text = ok ? "" : T("Введите ровно 12 цифр.", "Enter exactly 12 digits.");
        }

        private bool Current()
        {
            lock (ReminderSyncSettings.ConnectionGate)
                return !closed && profile == ConfigStore.DirectoryPath && epoch == ReminderSyncSettings.ConnectionEpoch;
        }

        private bool[] Run(string digits, PairCheck.Operation op)
        {
            if (!Current()) throw new PairCheck.Problem(PairCheck.Failure.Changed);
            var settings = ReminderSyncSettings.Load();
            if (settings == null || !settings.IsConfigured || settings.Provider != "webdav" ||
                settings.Username.Contains(":"))
                throw new PairCheck.Problem(PairCheck.Failure.Connection);
            string auth = null;
            var check = new PairCheck(settings.FolderUrl, digits, Current, (verb, uri, dest, bytes) => {
                if (auth == null) auth = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(settings.Username + ":" + settings.Password));
                return PairCheck.Http(auth, verb, uri, dest, bytes);
            });
            return check.Run(op, previous);
        }

        private async void Execute(PairCheck.Operation op)
        {
            if (busy || !PairCheck.Valid(code.Text)) return;
            string digits = code.Text;
            busy = true;
            generate.IsEnabled = code.IsEnabled = false;
            ResetView();
            status.Text = T("Проверяем папку…", "Checking the folder…");
            try
            {
                bool[] flags = await Task.Run(() => Run(digits, op));
                if (!Current()) throw new PairCheck.Problem(PairCheck.Failure.Changed);
                previous = flags;
                for (int i = 0; i < labels.Length; i++)
                {
                    marks[i].Content = (flags[i] ? "✓ " : T("Отметить · ", "Mark · ")) + labels[i];
                    marks[i].IsEnabled = !flags[i];
                }
                products.Visibility = Visibility.Visible;
                status.Text = T("Папка прочитана. Сверьте отметки на втором устройстве. Права участников не подтверждены.",
                    "Folder read. Compare marks on the other device. Participant roles are not verified.");
            }
            catch (PairCheck.Problem ex)
            {
                switch (ex.Reason)
                {
                    case PairCheck.Failure.Connection:
                        status.Text = T("Нужно подключение Mail.ru с отдельной личной папкой. Не используйте её для теста.", "Connect Mail.ru using a separate personal folder. Never use it for this check."); break;
                    case PairCheck.Failure.Permission:
                        status.Text = T("Mail.ru отклонил запрос. Проверьте доступ к папке и подключение.", "Mail.ru denied the request. Check access and your connection."); break;
                    case PairCheck.Failure.Missing:
                        status.Text = T("Метка не найдена. Сверьте код, доступ и запуск проверки владельцем.", "Marker missing. Check the code, access and whether the owner started the check."); break;
                    case PairCheck.Failure.Changed:
                        status.Text = T("Подключение изменилось. Откройте окно заново.", "Connection changed. Reopen the window."); break;
                    case PairCheck.Failure.Collision:
                        status.Text = T("Защита от перезаписи не подтверждена. Проверка остановлена.", "Overwrite protection not confirmed. Check stopped."); break;
                    default: status.Text = FailureText(); break;
                }
            }
            catch (Exception) { status.Text = FailureText(); }
            finally
            {
                busy = false;
                generate.IsEnabled = code.IsEnabled = true;
                refresh.IsEnabled = start.IsEnabled = Current() && PairCheck.Valid(code.Text);
            }
        }
        private string FailureText()
        {
            return T("Результат не подтверждён. Проверьте папку и нажмите «Обновить».", "Unconfirmed result. Check the folder and select Refresh.");
        }
    }
}
