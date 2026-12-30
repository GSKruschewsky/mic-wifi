using System;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Alo
{
    sealed class MainWindow : Window
    {
        readonly Settings settings = Settings.Load();
        readonly JitterBuffer buffer = new JitterBuffer();
        readonly MicOut mic;
        readonly Link link;
        readonly OrbView orb;
        readonly SolidColorBrush background = new SolidColorBrush(Theme.Mist);
        readonly DispatcherTimer timer;

        readonly TextBlock title, subtitle;
        readonly Button retry, create, addressLink, mute, shortcutLink;
        readonly FrameworkElement addressRow, mutePanel;
        readonly TextBox addressBox;

        bool onAir, typing, shownMuted;
        long searchingSince = Clock.Ms;

        // O microfone no Windows: existe, falta criar, está sendo criado ou não deu.
        bool creating, checking, unsupported;
        SetupResult lastSetup = SetupResult.Ok;
        long nextCheck;

        // Atalho de teclado do mudo
        const int MuteHotkey = 1;
        HwndSource source;
        bool choosing, taken;           // esperando a pessoa apertar as teclas; outro programa já usa este atalho
        string shortcutHint;

        public MainWindow()
        {
            Title = "Alô";
            Width = 360;
            Height = 486;
            ResizeMode = ResizeMode.CanMinimize;
            WindowStyle = WindowStyle.None;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = background;
            using (Stream icon = Resource("alo.ico"))
                Icon = BitmapFrame.Create(icon, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 48,
                ResizeBorderThickness = new Thickness(0),
                GlassFrameThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(0)
            });

            FrameworkElement ui;
            using (Stream xaml = Resource("MainWindow.xaml")) ui = (FrameworkElement)XamlReader.Load(xaml);
            Content = ui;

            title = Find<TextBlock>(ui, "Title");
            subtitle = Find<TextBlock>(ui, "Subtitle");
            retry = Find<Button>(ui, "RetryButton");
            create = Find<Button>(ui, "CreateButton");
            addressLink = Find<Button>(ui, "AddressLink");
            addressRow = Find<FrameworkElement>(ui, "AddressRow");
            addressBox = Find<TextBox>(ui, "AddressBox");
            mutePanel = Find<FrameworkElement>(ui, "MutePanel");
            mute = Find<Button>(ui, "MuteButton");
            shortcutLink = Find<Button>(ui, "ShortcutLink");

            orb = new OrbView(() => buffer.Level);
            Find<Border>(ui, "OrbPlace").Child = orb;

            Find<Button>(ui, "Minimize").Click += delegate { WindowState = WindowState.Minimized; };
            Find<Button>(ui, "Close").Click += delegate { Close(); };
            retry.Click += delegate { link.Retry(); Refresh(); };
            create.Click += delegate { CreateMic(); };
            addressLink.Click += delegate { typing = true; Refresh(); addressBox.Focus(); };
            Find<Button>(ui, "AddressButton").Click += delegate { ConnectToTyped(); };
            mute.Click += delegate { SetMute(!shownMuted); };   // faz o que está escrito no botão
            shortcutLink.Click += delegate { ChooseShortcut(!choosing); };
            PreviewKeyDown += OnShortcutKey;
            Deactivated += delegate { ChooseShortcut(false); };
            addressBox.KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Enter) ConnectToTyped(); };

            mic = new MicOut(buffer);
            mic.Endpoint = MicSetup.Find();
            if (mic.Endpoint != null) MicSetup.FixIcon(mic.Endpoint);
            unsupported = mic.Endpoint == null && !MicSetup.Supported;
            nextCheck = Clock.Ms + 5000;
            link = new Link(settings.Id, Environment.MachineName, settings.LastPhone, buffer.Push);
            link.Connected = buffer.Reset;

            timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Normal, delegate { Refresh(); }, Dispatcher);
            StateChanged += delegate { orb.Paused = WindowState == WindowState.Minimized; };
            Closed += delegate { Shutdown(); };
            Refresh();
        }

        void Refresh()
        {
            LinkState state = link.Current;
            bool muted = link.Muted, live = link.Live && !muted;
            string phone = link.PhoneName.Length > 0 ? link.PhoneName : "celular";
            CheckMic();
            bool missing = mic.Endpoint == null;
            mic.Active = state == LinkState.Connected && !missing;
            mic.Silent = muted;
            if (muted) buffer.Pause();
            if (state != LinkState.Searching) { searchingSince = Clock.Ms; typing = false; }

            string head, detail;
            if (missing) MissingMic(out head, out detail);
            else switch (state)
            {
                case LinkState.Asking:
                    head = "Confirme no celular";
                    detail = "Toque em Conectar na tela do " + phone + ".";
                    break;
                case LinkState.Refused:
                    head = "Conexão recusada";
                    detail = "O " + phone + " não aceitou este computador.";
                    break;
                case LinkState.Busy:
                    head = "Celular ocupado";
                    detail = "O " + phone + " já está conectado a outro computador.";
                    break;
                case LinkState.Connected:
                    if (!live)
                    {
                        head = "Falta ligar o microfone";
                        detail = "Ligue na tela do " + phone + ".";
                    }
                    else
                    {
                        head = "No ar";
                        detail = mic.Taken ? "O Alô de outro usuário deste PC está usando o microfone."
                               : mic.Muted ? "O Microfone Alô está mudo nas configurações do Windows."
                               : mic.InUse ? "Sua voz está indo para o programa que você abriu."
                               : "No Discord ou no jogo, escolha o Microfone Alô.";
                    }
                    break;
                default:
                    head = "Procurando seu celular";
                    detail = "Abra o Alô no celular, na mesma rede Wi‑Fi.";
                    break;
            }
            if (muted && !missing)
            {
                head = "Mudo";
                detail = "Ninguém está ouvindo você.";
            }
            Set(title, head);
            Set(subtitle, detail);

            bool stuck = !missing && state == LinkState.Searching && Clock.Ms - searchingSince > 8000;
            Show(retry, !missing && state == LinkState.Refused);
            Show(create, missing && !creating && !unsupported && lastSetup != SetupResult.Restart);
            Show(addressLink, stuck && !typing);
            Show(addressRow, !missing && state == LinkState.Searching && typing);
            live &= !missing;
            bool canMute = !missing && link.MicOn;
            if (!canMute) ChooseShortcut(false);
            Show(mutePanel, canMute);
            if (canMute)
            {
                shownMuted = muted;
                mute.Content = muted ? "Voltar a falar" : "Silenciar";
                shortcutLink.Content = ShortcutText();
            }

            orb.Show(live ? OrbMode.Live : muted && !missing ? OrbMode.Muted : missing ? (creating ? OrbMode.Searching : OrbMode.Ready) : state == LinkState.Connected ? OrbMode.Ready : OrbMode.Searching);
            if (live != onAir) { onAir = live; Paint(live ? Theme.Coral : Theme.Mist); }

            IPAddress last = link.LastPhone;
            if (state == LinkState.Connected && last != null && !last.Equals(settings.LastPhone))
            {
                settings.LastPhone = last;
                settings.Save();
            }
        }

        void SetMute(bool on)
        {
            link.Muted = on;
            Refresh();
        }

        string ShortcutText()
        {
            if (choosing) return shortcutHint;
            if (settings.Mute == null) return "Criar atalho de teclado";
            return taken ? settings.Mute.Label + " já está em uso. Trocar" : "Atalho: " + settings.Mute.Label;
        }

        /// <summary>Começa ou desiste de escolher o atalho. Enquanto escolhe, o atual fica solto para poder ser apertado.</summary>
        void ChooseShortcut(bool on)
        {
            if (choosing == on) return;
            choosing = on;
            shortcutHint = settings.Mute == null ? "Aperte as teclas do atalho (Esc cancela)" : "Aperte as teclas (Esc cancela, Del tira)";
            if (on) Shortcut.Unregister(source.Handle, MuteHotkey);
            else UseShortcut();
            Refresh();
        }

        void UseShortcut()
        {
            if (source == null) return;
            Shortcut.Unregister(source.Handle, MuteHotkey);
            taken = settings.Mute != null && !settings.Mute.Register(source.Handle, MuteHotkey);
        }

        void OnShortcutKey(object sender, KeyEventArgs e)
        {
            if (!choosing) return;
            e.Handled = true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey
                    : e.Key == Key.DeadCharProcessed ? e.DeadCharProcessedKey : e.Key;
            if (Shortcut.IsModifier(key)) return;
            ModifierKeys held = Keyboard.Modifiers;             // o WPF não conta a tecla Windows aqui
            if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) held |= ModifierKeys.Windows;
            bool clear = key == Key.Delete && held == ModifierKeys.None;
            if (key != Key.Escape)
            {
                Shortcut chosen = clear ? null : Shortcut.From(held, key);
                if (chosen == null && !clear)
                {
                    shortcutHint = "Use com Ctrl ou Alt, ou uma tecla F1 a F11";
                    Refresh();
                    return;
                }
                settings.Mute = chosen;
                settings.Save();
            }
            ChooseShortcut(false);
        }

        IntPtr OnMessage(IntPtr window, int message, IntPtr w, IntPtr l, ref bool handled)
        {
            if (message == Shortcut.Message && (int)w == MuteHotkey)
            {
                handled = true;
                if (mic.Endpoint != null && link.MicOn)
                {
                    SetMute(!link.Muted);
                    Tone.Play(link.Muted);
                }
            }
            return IntPtr.Zero;
        }

        void MissingMic(out string head, out string detail)
        {
            if (creating)
            {
                head = "Criando o microfone";
                detail = "Leva alguns segundos. O som do PC para e volta sozinho.";
            }
            else if (unsupported || lastSetup == SetupResult.Unsupported)
            {
                head = "Este PC não aceita o Alô";
                detail = "Ele precisa de uma placa-mãe com entrada Line In e do driver de som do próprio Windows.";
            }
            else if (lastSetup == SetupResult.Restart)
            {
                head = "Reinicie o computador";
                detail = "Depois disso, abra o Alô de novo para terminar de criar o microfone.";
            }
            else if (lastSetup == SetupResult.Privacy)
            {
                head = "Microfone bloqueado";
                detail = "Em Configurações > Privacidade > Microfone, permita os aplicativos da área de trabalho e tente de novo.";
            }
            else if (lastSetup == SetupResult.Failed)
            {
                head = "O microfone não foi criado";
                detail = "Feche jogos e chamadas e tente de novo.";
            }
            else
            {
                head = "Crie o microfone";
                detail = "O celular vai aparecer no Windows como Microfone Alô. É só uma vez.";
            }
        }

        /// <summary>De tempos em tempos confere se o microfone continua lá: uma atualização do Windows pode desfazer.</summary>
        void CheckMic()
        {
            if (creating || checking || Clock.Ms < nextCheck) return;
            checking = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string id = MicSetup.Find();
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    checking = false;
                    nextCheck = Clock.Ms + 5000;
                    if (!creating) mic.Endpoint = id;
                }));
            });
        }

        void CreateMic()
        {
            if (creating) return;
            creating = true;
            Refresh();
            ThreadPool.QueueUserWorkItem(delegate
            {
                SetupResult result = MicSetup.RunElevated(MicSetup.CreateArgument);
                string id = MicSetup.Find();
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    creating = false;
                    lastSetup = result;
                    // "Pronto" sem microfone à vista também é falha.
                    if (result == SetupResult.Ok && id == null) lastSetup = SetupResult.Failed;
                    mic.Endpoint = id;
                    nextCheck = Clock.Ms + 5000;
                    Refresh();
                }));
            });
        }

        void Paint(Color color)
        {
            if (SystemParameters.ClientAreaAnimation)
                background.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(color, TimeSpan.FromMilliseconds(220)));
            else
            {
                background.BeginAnimation(SolidColorBrush.ColorProperty, null);
                background.Color = color;
            }
        }

        void ConnectToTyped()
        {
            IPAddress address;
            string text = addressBox.Text.Trim();
            if (text.Split('.').Length != 4 || !IPAddress.TryParse(text, out address))
            {
                addressBox.SelectAll();
                addressBox.Focus();
                System.Media.SystemSounds.Beep.Play();
                return;
            }
            link.TryAddress(address);
        }

        void Shutdown()
        {
            timer.Stop();
            choosing = false;
            link.Dispose();
            mic.Dispose();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            source = (HwndSource)PresentationSource.FromVisual(this);
            source.AddHook(OnMessage);
            UseShortcut();
            int round = 2;                                   // cantos arredondados do Windows 11
            try { DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 33, ref round, 4); }
            catch (DllNotFoundException) { }
        }

        static T Find<T>(FrameworkElement root, string name) where T : class { return (T)root.FindName(name); }

        static void Set(TextBlock block, string text) { if (block.Text != text) block.Text = text; }

        static void Show(UIElement e, bool visible)
        {
            Visibility v = visible ? Visibility.Visible : Visibility.Collapsed;
            if (e.Visibility != v) e.Visibility = v;
        }

        static Stream Resource(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    }
}
