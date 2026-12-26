using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace DynamicIsland
{
    public partial class TranslationOverlayWindow : Window
    {
        public TranslationOverlayWindow(string original, string translated, string language, System.Windows.Forms.Screen screen)
        {
            InitializeComponent();
            SourceInitialized += (s, e) => Fill(screen);
            DpiChanged += (s, e) => Dispatcher.BeginInvoke(() => Fill(screen));
            TxtTitle.Text = $"Tradução para {language.ToLowerInvariant()}";
            TxtOriginal.Text = original;
            TxtTranslated.Text = translated;
            Loaded += (s, e) => Activate();
        }

        private void Fill(System.Windows.Forms.Screen screen) =>
            Native.Win32Api.SetBounds(this, screen.Bounds.Left, screen.Bounds.Top, screen.Bounds.Width, screen.Bounds.Height);

        private void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                System.Windows.Clipboard.SetText(TxtTranslated.Text);
                BtnCopy.Content = "Copiado";
            }
            catch (COMException)
            {
                BtnCopy.Content = "Tente de novo"; // another program is holding the clipboard
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

        // A click outside the card closes it
        private void Window_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!Card.IsMouseOver) Close();
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) Close();
        }
    }
}
