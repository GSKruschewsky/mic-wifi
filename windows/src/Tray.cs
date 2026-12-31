using System;
using System.IO;
using System.Reflection;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Alo
{
    /// <summary>
    /// O ícone do Alô perto do relógio. Com ele, fechar a janela não fecha o app: a voz e o atalho do mudo continuam,
    /// um clique no ícone traz a janela de volta, e sair de vez é pelo menu do botão direito.
    /// </summary>
    sealed class Tray : IDisposable
    {
        readonly Action open, quit;
        Forms.NotifyIcon icon;              // nulo enquanto a pessoa não quer o ícone
        string text = "Alô";

        public Tray(Action open, Action quit)
        {
            this.open = open;
            this.quit = quit;
        }

        /// <summary>Põe ou tira o ícone, na hora.</summary>
        public bool On
        {
            get { return icon != null; }
            set
            {
                if (value == On) return;
                if (!value) { Dispose(); return; }
                var first = new Forms.MenuItem("Abrir o Alô", delegate { open(); });
                first.DefaultItem = true;
                icon = new Forms.NotifyIcon();
                using (Stream image = Assembly.GetExecutingAssembly().GetManifestResourceStream("alo.ico"))
                    icon.Icon = new Drawing.Icon(image, Forms.SystemInformation.SmallIconSize);
                icon.Text = text;
                icon.ContextMenu = new Forms.ContextMenu(new[] { first, new Forms.MenuItem("Sair", delegate { quit(); }) });
                // O primeiro clique de um clique duplo já abre.
                icon.MouseClick += delegate(object s, Forms.MouseEventArgs e) { if (e.Button == Forms.MouseButtons.Left) open(); };
                icon.Visible = true;
            }
        }

        /// <summary>O que aparece ao parar o mouse no ícone. O Windows aceita até 63 letras.</summary>
        public string Text
        {
            set
            {
                if (value.Length > 63) value = value.Substring(0, 63);
                if (value == text) return;
                text = value;
                if (icon != null) icon.Text = value;
            }
        }

        /// <summary>
        /// Põe o ícone de novo. Logo que o Windows liga, ele às vezes recusa o ícone por estar ocupado abrindo tudo, e não
        /// avisa: sem isto, o Alô aberto junto com o Windows poderia ficar sem janela e sem ícone.
        /// </summary>
        public void Renew()
        {
            if (icon == null) return;
            icon.Visible = false;
            icon.Visible = true;
        }

        /// <summary>O aviso da primeira vez em que a janela é fechada e o app continua aberto.</summary>
        public void Hint()
        {
            if (icon != null)
                icon.ShowBalloonTip(10000, "O Alô continua aberto",
                    "Ele fica perto do relógio, às vezes atrás da setinha ^. Para fechar de vez, clique nele com o botão direito e escolha Sair.", Forms.ToolTipIcon.None);
        }

        public void Dispose()
        {
            if (icon == null) return;
            Drawing.Icon image = icon.Icon;
            Forms.ContextMenu menu = icon.ContextMenu;
            icon.Dispose();                 // tira o ícone na hora: sem isto ele fica lá, sem dono, até o mouse passar por cima
            image.Dispose();
            menu.Dispose();
            icon = null;
        }
    }
}
