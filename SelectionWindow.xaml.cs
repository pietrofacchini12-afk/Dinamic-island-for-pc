using System;
using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DynamicIsland
{
    public partial class SelectionWindow : Window
    {
        private System.Windows.Point _startPoint;
        private bool _isDragging = false;

        /// <summary>Selected area in pixels, relative to the selected monitor.</summary>
        public Rectangle? SelectedArea { get; private set; }

        /// <param name="screen">Monitor to select on (the one the island is on).</param>
        public SelectionWindow(System.Windows.Forms.Screen screen)
        {
            InitializeComponent();

            SourceInitialized += (s, e) => Native.Win32Api.SetBounds(this, screen.Bounds.Left, screen.Bounds.Top, screen.Bounds.Width, screen.Bounds.Height);
            DpiChanged += (s, e) => Dispatcher.BeginInvoke(() => Native.Win32Api.SetBounds(this, screen.Bounds.Left, screen.Bounds.Top, screen.Bounds.Width, screen.Bounds.Height));

            MouseLeftButtonDown += SelectionWindow_MouseLeftButtonDown;
            MouseMove += SelectionWindow_MouseMove;
            MouseLeftButtonUp += SelectionWindow_MouseLeftButtonUp;
            MouseRightButtonUp += (s, e) => Cancel();
            KeyDown += SelectionWindow_KeyDown;
            Loaded += (s, e) => { Activate(); Focus(); };
        }

        private void Cancel()
        {
            _isDragging = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            DialogResult = false;
        }

        private void SelectionWindow_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Cancel();
            }
        }

        private void SelectionWindow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _isDragging = true;
            _startPoint = e.GetPosition(SelectionCanvas);
            CaptureMouse(); // keep receiving MouseUp even if the cursor leaves the window

            Canvas.SetLeft(SelectionRectangle, _startPoint.X);
            Canvas.SetTop(SelectionRectangle, _startPoint.Y);
            SelectionRectangle.Width = 0;
            SelectionRectangle.Height = 0;
        }

        private void SelectionWindow_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!_isDragging) return;

            System.Windows.Point currentPoint = e.GetPosition(SelectionCanvas);

            double x = Math.Min(_startPoint.X, currentPoint.X);
            double y = Math.Min(_startPoint.Y, currentPoint.Y);
            double width = Math.Abs(_startPoint.X - currentPoint.X);
            double height = Math.Abs(_startPoint.Y - currentPoint.Y);

            Canvas.SetLeft(SelectionRectangle, x);
            Canvas.SetTop(SelectionRectangle, y);
            SelectionRectangle.Width = width;
            SelectionRectangle.Height = height;
        }

        private void SelectionWindow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isDragging) return;
            _isDragging = false;
            ReleaseMouseCapture();

            System.Windows.Point endPoint = e.GetPosition(SelectionCanvas);

            double left = Math.Max(0, Math.Min(_startPoint.X, endPoint.X));
            double top = Math.Max(0, Math.Min(_startPoint.Y, endPoint.Y));
            double right = Math.Min(ActualWidth, Math.Max(_startPoint.X, endPoint.X));
            double bottom = Math.Min(ActualHeight, Math.Max(_startPoint.Y, endPoint.Y));

            int width = (int)Math.Round(right - left);
            int height = (int)Math.Round(bottom - top);

            // A simple click (no real rectangle) means "translate the whole screen"
            if (width > 5 && height > 5)
            {
                double scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
                SelectedArea = new Rectangle((int)(left * scale), (int)(top * scale), (int)(width * scale), (int)(height * scale));
            }

            DialogResult = true;
        }
    }
}
