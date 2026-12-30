using System;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Input;

namespace Alo
{
    /// <summary>
    /// Um atalho de teclado que vale em qualquer programa, até com o Alô minimizado. Usa o registro de atalhos do
    /// próprio Windows, sem vigiar o teclado: é o jeito que jogos com anti-trapaça aceitam.
    /// </summary>
    sealed class Shortcut
    {
        public const int Message = 0x0312;      // WM_HOTKEY
        const uint NoRepeat = 0x4000;

        readonly ModifierKeys modifiers;
        readonly int key;                       // código da tecla no Windows

        Shortcut(ModifierKeys modifiers, int key) { this.modifiers = modifiers; this.key = key; }

        /// <summary>Nulo se a combinação atrapalharia a digitação: um atalho desses some dos outros programas.</summary>
        public static Shortcut From(ModifierKeys modifiers, Key pressed)
        {
            if ((modifiers & ModifierKeys.Windows) != 0) return null;                                // essas são do próprio Windows
            bool alone = (pressed >= Key.F1 && pressed <= Key.F24) || pressed == Key.Pause || pressed == Key.Scroll;
            if (!alone && (modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0) return null;
            int key = KeyInterop.VirtualKeyFromKey(pressed);
            return key == 0 ? null : new Shortcut(modifiers, key);
        }

        public static bool IsModifier(Key k)
        {
            return k == Key.LeftCtrl || k == Key.RightCtrl || k == Key.LeftAlt || k == Key.RightAlt || k == Key.LeftShift
                || k == Key.RightShift || k == Key.LWin || k == Key.RWin || k == Key.System || k == Key.None;
        }

        public bool Register(IntPtr window, int id) { return RegisterHotKey(window, id, (uint)modifiers | NoRepeat, (uint)key); }

        public static void Unregister(IntPtr window, int id) { UnregisterHotKey(window, id); }

        /// <summary>Como fica no alo.ini.</summary>
        public override string ToString() { return (int)modifiers + "," + key; }

        public static Shortcut Parse(string text)
        {
            string[] parts = text.Split(',');
            int modifiers, key;
            if (parts.Length != 2 || !int.TryParse(parts[0], out modifiers) || !int.TryParse(parts[1], out key)) return null;
            return From((ModifierKeys)modifiers, KeyInterop.KeyFromVirtualKey(key));
        }

        /// <summary>Como aparece na tela, com o nome da tecla no idioma do Windows.</summary>
        public string Label
        {
            get
            {
                var s = new StringBuilder();
                if ((modifiers & ModifierKeys.Control) != 0) s.Append("Ctrl + ");
                if ((modifiers & ModifierKeys.Alt) != 0) s.Append("Alt + ");
                if ((modifiers & ModifierKeys.Shift) != 0) s.Append("Shift + ");
                return s.Append(KeyName()).ToString();
            }
        }

        string KeyName()
        {
            Key k = KeyInterop.KeyFromVirtualKey(key);
            switch (k)
            {
                // O Windows confunde estas com as do teclado numérico
                case Key.Insert: return "Insert";
                case Key.Delete: return "Delete";
                case Key.Home: return "Home";
                case Key.End: return "End";
                case Key.PageUp: return "Page Up";
                case Key.PageDown: return "Page Down";
                case Key.Up: return "seta para cima";
                case Key.Down: return "seta para baixo";
                case Key.Left: return "seta para a esquerda";
                case Key.Right: return "seta para a direita";
                case Key.Pause: return "Pause";
                case Key.PrintScreen: return "Print Screen";
                case Key.NumLock: return "Num Lock";
            }
            var name = new StringBuilder(32);
            uint place = MapVirtualKey((uint)key, 0) << 16;
            return place != 0 && GetKeyNameText((int)place, name, name.Capacity) > 0 ? name.ToString() : k.ToString();
        }

        [DllImport("user32.dll")]
        static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll")]
        static extern bool UnregisterHotKey(IntPtr window, int id);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MapVirtualKeyW")]
        static extern uint MapVirtualKey(uint code, uint kind);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetKeyNameText(int place, StringBuilder name, int size);
    }

    /// <summary>Dois toques curtos: com o atalho, no meio de um jogo, é o único jeito de saber se ficou mudo.</summary>
    static class Tone
    {
        static readonly SoundPlayer Off = Make(520, 390), On = Make(390, 520);

        public static void Play(bool muted) { (muted ? Off : On).Play(); }

        static SoundPlayer Make(double first, double second)
        {
            const int rate = 48000, half = rate * 7 / 100;
            var wav = new MemoryStream();
            var w = new BinaryWriter(wav);
            w.Write(0x46464952); w.Write(36 + half * 4); w.Write(0x45564157);                          // RIFF, WAVE
            w.Write(0x20746D66); w.Write(16); w.Write((short)1); w.Write((short)1);                     // fmt: PCM, mono
            w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(0x61746164); w.Write(half * 4);                                                     // data
            for (int i = 0; i < half * 2; i++)
            {
                double t = (double)(i % half) / rate, edge = Math.Sin(Math.PI * (i % half) / half);     // sem estalo nas pontas
                w.Write((short)(4000 * edge * Math.Sin(2 * Math.PI * (i < half ? first : second) * t)));
            }
            wav.Position = 0;
            var player = new SoundPlayer(wav);
            player.Load();
            return player;
        }
    }
}
