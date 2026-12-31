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
        readonly FrameworkElement addressRow, mutePanel, createPanel;
        readonly TextBox addressBox;

        bool onAir, typing, shownMuted;
        long searchingSince = Clock.Ms;

        // O microfone no Windows: existe, falta criar, está sendo criado ou não deu.
        bool creating, checking, unsupported, outdated, borrowed;
        bool pcSound;                           // o som do PC está saindo no cabo: quem escuta o microfone ouve o PC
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
            createPanel = Find<FrameworkElement>(ui, "CreatePanel");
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
            Find<Button>(ui, "CableLink").Click += delegate { OpenCableSite(); };
            addressLink.Click += delegate { typing = true; Refresh(); addressBox.Focus(); };
            Find<Button>(ui, "AddressButton").Click += delegate { ConnectToTyped(); };
            mute.Click += delegate { SetMute(!shownMuted); };   // faz o que está escrito no botão
            shortcutLink.Click += delegate { ChooseShortcut(!choosing); };
            PreviewKeyDown += OnShortcutKey;
            Deactivated += delegate { ChooseShortcut(false); };
            addressBox.KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Enter) ConnectToTyped(); };

            mic = new MicOut(buffer);
            mic.Target = MicSetup.Find();
            outdated = MicSetup.Outdated;
            borrowed = MicSetup.Borrowed;
            unsupported = mic.Target == null && !MicSetup.Supported;
            ThreadPool.QueueUserWorkItem(delegate { MicSetup.KeepDefaults(); });
            nextCheck = Clock.Ms + 5000;
            link = new Link(settings.Id, Environment.MachineName, settings.LastPhone, buffer.Push, PcStatus(mic.Target == null, false));
            link.Connected = buffer.Reset;

            timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Normal, delegate { Refresh(); }, Dispatcher);
            StateChanged += delegate { orb.Paused = WindowState == WindowState.Minimized; };
            Closed += delegate { Shutdown(); };
            Refresh();
        }

        void Refresh()
        {
            LinkState state = link.Current;
            bool muted = link.Muted;
            string phone = link.PhoneName.Length > 0 ? link.PhoneName : "celular";
            CheckMic();
            Mic target = mic.Target;
            bool missing = target == null;
            // Só ocupa o cabo quando há voz para mandar: celular conectado e com o microfone ligado.
            mic.Active = state == LinkState.Connected && !missing && (link.MicOn || link.Live);
            mic.Silent = muted;
            if (muted) buffer.Pause();
            // O celular mostra o mesmo que esta janela: sem microfone aqui, ele não fica "No ar".
            bool busy = !missing && mic.Blocked;
            link.Status = PcStatus(missing, busy);
            bool live = link.Live && !muted;                // depois do aviso: ao ficar pronto, a janela já conta com a voz que vem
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
                    if (busy)                               // antes de "falta ligar": com o cabo ocupado o celular nem manda a voz
                    {
                        head = "Microfone ocupado";
                        detail = "Outro programa de som está usando o cabo do Alô sozinho. Feche esse programa.";
                    }
                    else if (!live)
                    {
                        head = "Falta ligar o microfone";
                        detail = "Ligue na tela do " + phone + ".";
                    }
                    else
                    {
                        head = "No ar";
                        detail = mic.Taken ? "O Alô de outro usuário deste PC está usando o microfone."
                               : mic.Muted ? "O " + target.Name + " está mudo nas configurações do Windows."
                               : mic.FeedMuted ? "A saída " + target.Feed + " está muda no Windows. Tire o mudo dela."
                               : pcSound ? "O som do PC está indo para o microfone. No Windows, troque a saída de som."
                               : mic.InUse ? "Sua voz está indo para o programa que você abriu."
                               : "No Discord ou no jogo, escolha o " + target.Name + ".";
                    }
                    break;
                default:
                    head = "Procurando seu celular";
                    detail = "Abra o Alô no celular, na mesma rede Wi‑Fi.";
                    break;
            }
            if (muted && !missing && !busy)
            {
                head = "Mudo";
                // O mudo do Alô cala só a voz: o som do PC que cai no cabo continua chegando a quem escuta.
                detail = pcSound && !mic.Muted && !mic.FeedMuted ? "O som do PC está indo para o microfone. No Windows, troque a saída de som."
                       : "Ninguém está ouvindo você.";
            }
            Set(title, head);
            Set(subtitle, detail);

            bool stuck = !missing && state == LinkState.Searching && Clock.Ms - searchingSince > 8000;
            Show(retry, !missing && state == LinkState.Refused);
            Show(createPanel, missing && !creating && !unsupported && lastSetup != SetupResult.Restart);
            create.Content = outdated ? "Atualizar microfone" : "Criar microfone";
            Show(addressLink, stuck && !typing);
            Show(addressRow, !missing && state == LinkState.Searching && typing);
            live &= !missing && !busy;
            bool canMute = !missing && !busy && link.MicOn;
            if (!canMute) ChooseShortcut(false);
            Show(mutePanel, canMute);
            if (canMute)
            {
                shownMuted = muted;
                mute.Content = muted ? "Voltar a falar" : "Silenciar";
                shortcutLink.Content = ShortcutText();
            }

            orb.Show(live ? OrbMode.Live : muted && !missing && !busy ? OrbMode.Muted : missing ? (creating ? OrbMode.Searching : OrbMode.Ready) : state == LinkState.Connected ? OrbMode.Ready : OrbMode.Searching);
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
                if (mic.Target != null && !mic.Blocked && link.MicOn)
                {
                    SetMute(!link.Muted);
                    Tone.Play(link.Muted);
                }
            }
            return IntPtr.Zero;
        }

        /// <summary>O que o celular precisa saber deste PC (vai no HELLO): 0 pronto, 1 falta criar o microfone, 2 ocupado, 3 não vai ouvir.</summary>
        byte PcStatus(bool missing, bool busy)
        {
            if (!missing) return (byte)(busy ? 2 : 0);
            bool stuck = !creating && (unsupported || lastSetup == SetupResult.Unsupported || lastSetup == SetupResult.Restart);
            return (byte)(stuck ? 3 : 1);                   // 3: não há "Criar microfone" para clicar (reiniciar, ou este PC não aceita)
        }

        void MissingMic(out string head, out string detail)
        {
            if (creating)
            {
                head = outdated ? "Atualizando o microfone" : "Criando o microfone";
                detail = outdated ? "Leva alguns segundos. O som do PC para e volta sozinho." : "Leva alguns segundos.";
            }
            else if (unsupported || lastSetup == SetupResult.Unsupported)
            {
                head = "Este PC não aceita o Alô";
                detail = outdated ? "Esta versão precisa do Windows 10 1809 ou mais novo. Neste PC, continue com o Alô 1.2.1."
                                  : "Ele precisa do Windows 10 (versão 1809 ou mais nova) ou 11, de 64 bits.";
            }
            else if (lastSetup == SetupResult.Restart)
            {
                head = "Reinicie o computador";
                detail = "Depois disso, abra o Alô de novo para terminar de criar o microfone.";
            }
            else if (lastSetup == SetupResult.Broken)
            {
                head = "O VB-CABLE não funciona";
                detail = "O VB-CABLE deste PC não liga. Reinicie o PC; se continuar, remova o VB-CABLE e abra o Alô.";
            }
            else if (lastSetup == SetupResult.Failed)
            {
                head = "Microfone não criado";
                detail = "Feche jogos e chamadas e tente de novo. Se continuar, reinicie o PC.";
            }
            else if (outdated)
            {
                head = "Atualize o microfone";
                detail = borrowed ? "O Alô mudou nesta versão e passa a usar o VB-CABLE que já está neste PC. É só uma vez."
                                  : "O Microfone Alô mudou nesta versão e precisa ser criado de novo. É só uma vez.";
            }
            else
            {
                head = "Crie o microfone";
                detail = borrowed ? "O Alô vai usar o VB-CABLE que já está neste PC. É só uma vez."
                                  : "O celular vai aparecer no Windows como Microfone Alô. É só uma vez.";
            }
        }

        /// <summary>De tempos em tempos confere se o microfone continua lá: uma atualização do Windows pode desfazer.</summary>
        void CheckMic()
        {
            if (creating || checking || Clock.Ms < nextCheck) return;
            checking = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                Mic found = MicSetup.Find();
                bool old = MicSetup.Outdated, others = MicSetup.Borrowed;
                bool leak = false;
                try { leak = found != null && MicSetup.Forced == null && Cable.HearsPc(); }
                catch (COMException) { }
                catch (InvalidCastException) { }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (System.Security.SecurityException) { }
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    checking = false;
                    pcSound = leak;
                    nextCheck = Clock.Ms + 5000;
                    if (creating) return;
                    // O mesmo microfone continua sendo o mesmo objeto: trocar à toa fecharia e abriria o som.
                    Mic now = mic.Target;
                    if (found == null || now == null || found.Render != now.Render || found.Capture != now.Capture || found.Name != now.Name) mic.Target = found;
                    outdated = old;
                    borrowed = others;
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
                Mic found = MicSetup.Find();
                bool old = MicSetup.Outdated, others = MicSetup.Borrowed;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    creating = false;
                    lastSetup = result;
                    // "Pronto" sem microfone à vista também é falha.
                    if (result == SetupResult.Ok && found == null) lastSetup = SetupResult.Failed;
                    mic.Target = found;
                    outdated = old;
                    borrowed = others;
                    nextCheck = Clock.Ms + 5000;
                    Refresh();
                }));
            });
        }

        /// <summary>A VB-Audio pede que quem distribui o VB-CABLE diga de onde ele vem e que ele vive de doações.</summary>
        static void OpenCableSite()
        {
            try { System.Diagnostics.Process.Start("https://www.vb-cable.com").Dispose(); }
            catch (Exception) { }                               // sem navegador, o endereço continua escrito no botão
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
