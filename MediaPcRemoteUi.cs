using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Net.Codecrete.QrCodeGenerator;
using System.Windows.Threading;

namespace AppShelf
{
    internal static class MediaPcQr
    {
        internal static System.Drawing.Bitmap Bitmap(string text)
        {
            if (String.IsNullOrEmpty(text) || text.Length>512) throw new ArgumentException("Invalid pairing URI");
            return QrCode.EncodeText(text,QrCode.Ecc.Medium).ToBitmap(6,4);
        }
        internal static BitmapSource Image(string uri)
        {
            using (var bitmap=Bitmap(uri))
            using (var stream=new MemoryStream())
            {
                bitmap.Save(stream,System.Drawing.Imaging.ImageFormat.Png);
                stream.Position=0;
                var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=stream;image.EndInit();image.Freeze();
                return image;
            }
        }
    }
    public sealed partial class MainWindow
    {
        private MediaPcStore _mediaPcStore;
        private MediaPcProtocol _mediaPcProtocol;
        private MediaPcServer _mediaPcServer;
        private Window _mediaPcDialog;
        private Action _mediaPcDialogRefresh;
        private string MediaPcIdentityPath { get { return System.IO.Path.Combine(ConfigStore.LocalDataDirectory,"media-pc.identity"); } }

        private void StopMediaPc()
        {
            if (_mediaPcServer!=null) _mediaPcServer.Dispose();
            _mediaPcServer=null; _mediaPcProtocol=null;
            if (_mediaPcStore!=null) _mediaPcStore.Dispose();
            _mediaPcStore=null;
        }
        private bool MediaPcRunning { get { return _mediaPcServer!=null && _mediaPcServer.Running; } }

        private void ApplyMediaPc()
        {
            // Only an existing opted-in local identity can restart access.
            // No new certificate or listening socket on an unpaired install.
            if (!_config.MusicEnabled) { StopMediaPc(); return; }
            if (MediaPcRunning || !File.Exists(MediaPcIdentityPath)) return;
            try
            {
                if (_mediaPcStore==null) _mediaPcStore=new MediaPcStore(MediaPcIdentityPath);
                var saved=_mediaPcStore.Identity;
                if (!saved.Enabled) return;
                var selected=MediaPcInterface.PrivateInterfaces().FirstOrDefault(x=>x.Address.ToString()==saved.Address &&
                    x.Adapter==saved.Adapter && x.Network==saved.Network);
                if (selected!=null) StartMediaPc(selected);
            }
            catch { StopMediaPc(); /* No secrets in logs; settings show unavailable. */ }
        }

        private bool StartMediaPc(MediaPcInterface selected)
        {
            if (!_config.MusicEnabled || selected==null || !selected.StillPrivate()) return false;
            StopMediaPc();
            try
            {
                _mediaPcStore=new MediaPcStore(MediaPcIdentityPath);
                var identity=_mediaPcStore.Identity;
                _mediaPcProtocol=new MediaPcProtocol(_mediaPcStore,Dispatcher,delegate { return _config.MusicEnabled ? _music : null; },
                    delegate { var visible=_mediaPcDialogRefresh; if (visible!=null) visible(); });
                _mediaPcServer=new MediaPcServer(selected.Address,MediaPcWire.Port,_mediaPcStore.Certificate,_mediaPcProtocol,
                    selected.StillPrivate,delegate(System.Net.IPAddress peer) { return MediaPcWire.SameSubnet(selected.Address,peer,selected.Mask); });
                identity.Enabled=true;
                identity.Address=selected.Address.ToString(); identity.Adapter=selected.Adapter; identity.Network=selected.Network;
                _mediaPcStore.Save();
                return true;
            }
            catch { StopMediaPc(); return false; }
        }

        private bool DisableMediaPc()
        {
            try
            {
                if (_mediaPcStore==null && File.Exists(MediaPcIdentityPath)) _mediaPcStore=new MediaPcStore(MediaPcIdentityPath);
                if (_mediaPcStore!=null) { _mediaPcStore.Identity.Enabled=false; _mediaPcStore.Save(); }
                StopMediaPc(); return true;
            }
            catch { StopMediaPc(); return false; }
        }

        private void ShowMediaPcSettings(Window owner)
        {
            if (!_config.MusicEnabled)
            {
                MessageBox.Show(owner,UiLanguage.T("Сначала включите управление музыкой Windows и сохраните настройки.",
                    "Enable Windows media controls and save settings first."),UiLanguage.T("Медиа ПК","PC media"),MessageBoxButton.OK,MessageBoxImage.Information);
                return;
            }
            if (_mediaPcDialog!=null) { _mediaPcDialog.Activate(); return; }
            if (_mediaPcStore==null && File.Exists(MediaPcIdentityPath))
            {
                try { _mediaPcStore=new MediaPcStore(MediaPcIdentityPath); }
                catch { StopMediaPc(); }
            }
            Window w=new Window { Title=UiLanguage.T("Медиа ПК — управление с часов","PC media — watch control"), Owner=owner,
                Tag="MediaPcSettings",Width=530,Height=530,MinWidth=390,MinHeight=410,WindowStartupLocation=WindowStartupLocation.CenterOwner };
            _mediaPcDialog=w; FluentUi.PrepareWindow(w);
            var scroll=new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };
            FluentUi.StyleSettingsScroll(scroll); w.Content=scroll;
            var layout=new StackPanel { Margin=new Thickness(20) }; scroll.Content=layout;
            var description=Text(UiLanguage.T("Разрешите доступ только в вашей частной локальной сети. AppShelf не меняет настройки брандмауэра и не открывает Интернет.",
                "Allow access only on your private local network. AppShelf does not change firewall settings or open Internet access."),13,MutedBrush);
            description.TextWrapping=TextWrapping.Wrap; description.Margin=new Thickness(0,0,0,12); layout.Children.Add(description);
            var status=Text("",14,WhiteBrush); status.Tag="MediaPcStatus"; status.TextWrapping=TextWrapping.Wrap; layout.Children.Add(status);
            var network=new ComboBox { Tag="MediaPcNetwork", Margin=new Thickness(0,8,0,8),MinHeight=32 };
            layout.Children.Add(network);
            Action loadNetworks=delegate
            {
                string previous=network.SelectedItem==null?"":network.SelectedItem.ToString();
                network.ItemsSource=MediaPcInterface.PrivateInterfaces();
                foreach(var item in network.Items) if(item.ToString()==previous) {network.SelectedItem=item;break;}
                if(network.SelectedItem==null && network.Items.Count==1) network.SelectedIndex=0;
            };
            loadNetworks();
            var row=new WrapPanel {Margin=new Thickness(0,0,0,10)}; layout.Children.Add(row);
            Button enable=ActionButton(UiLanguage.T("Включить","Enable"),false); enable.Tag="MediaPcEnable"; row.Children.Add(enable);
            Button disable=ActionButton(UiLanguage.T("Выключить","Disable"),false); disable.Tag="MediaPcDisable"; row.Children.Add(disable);
            Button scan=ActionButton(UiLanguage.T("Обновить сети","Refresh networks"),false); row.Children.Add(scan);
            Button begin=ActionButton(UiLanguage.T("Подключить телефон","Pair phone"),true); begin.Tag="MediaPcBeginPair"; layout.Children.Add(begin);
            var uri=new TextBox { Tag="MediaPcPairUri",IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6),
                Visibility=Visibility.Collapsed,MinHeight=52 };
            layout.Children.Add(uri);
            var qrImage=new Image { Width=300,Height=300,Stretch=Stretch.Uniform,Visibility=Visibility.Collapsed,HorizontalAlignment=HorizontalAlignment.Left,Tag="MediaPcPairQr" };
            RenderOptions.SetBitmapScalingMode(qrImage,BitmapScalingMode.NearestNeighbor);
            System.Windows.Automation.AutomationProperties.SetName(qrImage,UiLanguage.T("QR-код подключения телефона","Phone pairing QR code"));
            layout.Children.Add(qrImage);
            var pairHint=Text(UiLanguage.T("Сканируйте в PocketHub. Код действует 2 минуты.","Scan in PocketHub. Code expires in 2 minutes."),12,MutedBrush);pairHint.TextWrapping=TextWrapping.Wrap;pairHint.Visibility=Visibility.Collapsed;layout.Children.Add(pairHint);
            Button copy=ActionButton(UiLanguage.T("Копировать код подключения","Copy pairing code"),false); copy.Tag="MediaPcCopyPair"; copy.Visibility=Visibility.Collapsed; layout.Children.Add(copy);
            var pending=Text("",14,WhiteBrush); pending.Tag="MediaPcPending"; pending.TextWrapping=TextWrapping.Wrap; pending.Margin=new Thickness(0,10,0,4); layout.Children.Add(pending);
            var decision=new WrapPanel(); layout.Children.Add(decision);
            Button accept=ActionButton(UiLanguage.T("Подтвердить","Approve"),true); accept.Tag="MediaPcApprove"; decision.Children.Add(accept);
            Button deny=ActionButton(UiLanguage.T("Отклонить","Deny"),false); deny.Tag="MediaPcDeny"; decision.Children.Add(deny);
            layout.Children.Add(Text(UiLanguage.T("Подключённые телефоны","Paired phones"),13,MutedBrush));
            var devices=new ListBox { Tag="MediaPcPhones",MinHeight=65,MaxHeight=125,DisplayMemberPath="Name",Margin=new Thickness(0,6,0,6) }; layout.Children.Add(devices);
            Button revoke=ActionButton(UiLanguage.T("Отозвать доступ","Revoke access"),false); revoke.Tag="MediaPcRevoke"; layout.Children.Add(revoke);
            Button qrLicense=ActionButton(UiLanguage.T("Лицензия QR-кода","QR encoder license"),false);layout.Children.Add(qrLicense);
            qrLicense.Click+=delegate
            {
                try
                {
                    using(var input=typeof(MainWindow).Assembly.GetManifestResourceStream("AppShelf.MediaQrLicense"))
                    using(var reader=new StreamReader(input))
                        System.Windows.MessageBox.Show(w,reader.ReadToEnd(),"MIT",MessageBoxButton.OK,MessageBoxImage.Information);
                }
                catch { /* Test-only assemblies need not carry embedded resources. */ }
            };
            Button done=ActionButton(UiLanguage.T("Закрыть","Close"),false); done.Margin=new Thickness(0,12,0,0); layout.Children.Add(done);
            long pairUntil=0; string error=""; string displayedPending=null;
            Action clearCode=delegate { uri.Text=""; uri.Visibility=Visibility.Collapsed; copy.Visibility=Visibility.Collapsed; qrImage.Source=null; qrImage.Visibility=Visibility.Collapsed; pairHint.Visibility=Visibility.Collapsed; pairUntil=0; };
            Action refresh=delegate
            {
                bool running=MediaPcRunning;
                status.Text=String.IsNullOrEmpty(error) ? running
                    ? UiLanguage.T("Доступ включён · порт 47610","Access on · port 47610")
                    : UiLanguage.T("Доступ выключен или сеть недоступна","Access off or network unavailable") : error;
                enable.IsEnabled=!running && network.SelectedItem!=null;
                disable.IsEnabled=running || (_mediaPcStore!=null && _mediaPcStore.Identity.Enabled);
                network.IsEnabled=!running; scan.IsEnabled=!running; begin.IsEnabled=running;
                if(!running || pairUntil!=0 && MediaPcWire.Now>=pairUntil) clearCode();
                string name=running?_mediaPcProtocol.PendingName:null;
                pending.Text=name==null?"":UiLanguage.T("Запрос подключения: ","Pairing request: ")+name;
                accept.IsEnabled=deny.IsEnabled=name!=null;
                if(name!=null && name!=displayedPending) { pending.BringIntoView(); accept.BringIntoView(); }
                displayedPending=name;
                string selected=devices.SelectedItem is MediaPcDevice?((MediaPcDevice)devices.SelectedItem).Id:null;
                var list=_mediaPcProtocol!=null?_mediaPcProtocol.Phones:_mediaPcStore!=null?_mediaPcStore.Identity.Phones.Select(p=>new MediaPcDevice{Id=p.Id,Name=p.Name}).ToList():new List<MediaPcDevice>();
                // Avoid resetting selection on every update.
                var old=devices.ItemsSource as List<MediaPcDevice>;
                if(old==null || old.Count!=list.Count || old.Where((x,i)=>x.Id!=list[i].Id||x.Name!=list[i].Name).Any()) {
                    devices.ItemsSource=list;
                    if(selected!=null) devices.SelectedItem=list.FirstOrDefault(p=>p.Id==selected);
                }
                revoke.IsEnabled=devices.SelectedItem!=null;
            };
            _mediaPcDialogRefresh=refresh;
            network.SelectionChanged+=delegate{refresh();};
            devices.SelectionChanged+=delegate{revoke.IsEnabled=devices.SelectedItem!=null;};
            scan.Click+=delegate{loadNetworks(); error=""; refresh();};
            enable.Click+=delegate
            {
                var selected=network.SelectedItem as MediaPcInterface;
                error=StartMediaPc(selected)?"":UiLanguage.T("Не удалось включить доступ. Проверьте частную сеть, порт 47610 и разрешение брандмауэра вручную.",
                    "Could not enable access. Check the private network, port 47610 and firewall permission manually.");
                refresh();
            };
            disable.Click+=delegate
            {
                error=DisableMediaPc()?"":UiLanguage.T("Доступ остановлен, но не удалось сохранить настройку.","Access stopped, but the preference could not be saved.");
                clearCode(); refresh();
            };
            begin.Click+=delegate
            {
                if(!MediaPcRunning)return;
                try
                {
                    string proof=_mediaPcProtocol.BeginPair();
                    uri.Text="pockethub-media://pair?v=1&host="+_mediaPcStore.Identity.Address+"&port="+MediaPcWire.Port+
                        "&pc="+_mediaPcProtocol.PcId+"&pin="+_mediaPcStore.Pin+"&proof="+proof;
                    copy.Visibility=pairHint.Visibility=Visibility.Visible;
                    pairUntil=MediaPcWire.After(120);
                    qrImage.Source=MediaPcQr.Image(uri.Text);qrImage.Visibility=Visibility.Visible;qrImage.BringIntoView();
                    error="";
                }
                catch { clearCode(); error=UiLanguage.T("Не удалось создать подключение.","Could not create pairing."); }
                refresh();
            };
            copy.Click+=delegate { if (pairUntil>MediaPcWire.Now && uri.Text.Length>0) try { System.Windows.Clipboard.SetText(uri.Text); } catch { error=UiLanguage.T("Не удалось скопировать.","Could not copy."); refresh(); } };
            accept.Click+=delegate { if(_mediaPcProtocol!=null) { error=_mediaPcProtocol.Approve(true)?"":UiLanguage.T("Не удалось подтвердить устройство.","Could not approve device."); } clearCode(); refresh(); };
            deny.Click+=delegate { if(_mediaPcProtocol!=null) _mediaPcProtocol.Approve(false); clearCode(); refresh(); };
            revoke.Click+=delegate
            {
                var phone=devices.SelectedItem as MediaPcDevice; if(phone==null)return;
                bool confirmed=MessageBox.Show(w,UiLanguage.T("Отозвать доступ этого телефона?","Revoke access for this phone?"),
                    UiLanguage.T("Медиа ПК","PC media"),MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes;
                if(!confirmed)return;
                bool changed=false;
                if(_mediaPcProtocol!=null) changed=_mediaPcProtocol.Revoke(phone.Id);
                else if(_mediaPcStore!=null)
                {
                    var data=_mediaPcStore.Identity.Phones.FirstOrDefault(p=>p.Id==phone.Id);
                    if(data!=null){ _mediaPcStore.Identity.Phones.Remove(data); try{_mediaPcStore.Save();changed=true;}catch{_mediaPcStore.Identity.Phones.Add(data);} }
                }
                error=changed?"":UiLanguage.T("Не удалось отозвать доступ.","Could not revoke access.");
                refresh();
            };
            done.Click+=delegate{w.Close();};
            var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(300) };
            timer.Tick+=delegate{refresh();};
            w.Closed+=delegate
            {
                timer.Stop(); clearCode(); if(_mediaPcProtocol!=null)_mediaPcProtocol.CancelPair();
                _mediaPcDialogRefresh=null; _mediaPcDialog=null;
            };
            timer.Start();refresh();w.ShowDialog();
        }
    }
}
