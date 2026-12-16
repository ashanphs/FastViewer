using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ImageMagick;
using Microsoft.Win32;

namespace FastViewer
{
    public partial class MainWindow : Window
    {
        private List<string> _imageFiles = new();
        private int _currentIndex = -1;
        private MagickImage? _currentMagickImage;

        private bool _isDragging;
        private Point _dragStart;
        private bool _isCroppingMode;
        private Point _cropStart;

        private readonly List<BitmapSource> _gifFrames = new();
        private readonly DispatcherTimer _gifTimer = new();
        private int _gifFrameIndex;

        private static readonly HashSet<string> SupportedExts = new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp", ".ico",
            ".psd", ".heic", ".heif", ".raw", ".cr2", ".nef", ".arw", ".dng", ".tif", ".tiff"
        };

        public MainWindow()
        {
            InitializeComponent();
            _gifTimer.Tick += GifTimer_Tick;

            string[] args = Environment.GetCommandLineArgs();
            if (args.Length > 1 && File.Exists(args[1]))
            {
                Loaded += async (_, _) => await LoadFolderAndShowAsync(args[1]);
            }
        }

        private void Window_MouseEnter(object sender, MouseEventArgs e) => FadeBars(1.0);
        private void Window_MouseLeave(object sender, MouseEventArgs e) => FadeBars(0.0);

        private void FadeBars(double targetOpacity)
        {
            var anim = new DoubleAnimation(targetOpacity, TimeSpan.FromMilliseconds(180));
            TopBar.BeginAnimation(OpacityProperty, anim);
            BottomBar.BeginAnimation(OpacityProperty, anim);
        }

        private void TopBar_DragMove(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed) DragMove();
        }
        private void BtnMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void BtnMax_Click(object sender, RoutedEventArgs e) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

        private async Task LoadFolderAndShowAsync(string filePath)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(filePath))!;
            _imageFiles = Directory.GetFiles(dir)
                                   .Where(f => SupportedExts.Contains(Path.GetExtension(f)))
                                   .OrderBy(f => f)
                                   .ToList();
            _currentIndex = _imageFiles.FindIndex(f => f.Equals(Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase));
            if (_currentIndex < 0) _currentIndex = 0;

            await ShowCurrentImageAsync();
        }

        private async Task ShowCurrentImageAsync()
        {
            if (_imageFiles.Count == 0) return;
            string path = _imageFiles[_currentIndex];
            string ext = Path.GetExtension(path).ToLower();

            _gifTimer.Stop();
            _gifFrames.Clear();
            BtnGifToggle.Visibility = Visibility.Collapsed;
            ExitCropMode();

            InfoText.Text = $"加载中... {Path.GetFileName(path)}";

            try
            {
                if (ext == ".gif")
                {
                    await LoadGifAsync(path);
                }
                else
                {
                    var bmp = await Task.Run(() =>
                    {
                        _currentMagickImage?.Dispose();
                        string readPath = ext == ".psd" ? $"{path}[0]" : path;
                        _currentMagickImage = new MagickImage(readPath);
                        _currentMagickImage.AutoOrient();
                        return _currentMagickImage.ToBitmapSource();
                    });

                    bmp.Freeze();
                    MainImage.Source = bmp;
                }

                FitToWindow();
                var fi = new FileInfo(path);
                InfoText.Text = $"[{_currentIndex + 1}/{_imageFiles.Count}] {fi.Name} | {MainImage.Source.Width}×{MainImage.Source.Height} | {fi.Length / 1024.0:F1} KB";
            }
            catch (Exception ex)
            {
                InfoText.Text = $"解码失败: {ex.Message}";
            }
        }

        private async Task LoadGifAsync(string path)
        {
            var (frames, delayMs) = await Task.Run(() =>
            {
                using var collection = new MagickImageCollection(path);
                collection.Coalesce();
                var list = new List<BitmapSource>();
                foreach (var frame in collection)
                {
                    var bs = frame.ToBitmapSource();
                    bs.Freeze();
                    list.Add(bs);
                }
                int delay = collection.Count > 0 ? (int)collection[0].AnimationDelay * 10 : 100;
                return (list, Math.Max(delay, 20));
            });

            _gifFrames.AddRange(frames);
            if (_gifFrames.Count > 0)
            {
                _gifFrameIndex = 0;
                MainImage.Source = _gifFrames[0];
                if (_gifFrames.Count > 1)
                {
                    _gifTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
                    _gifTimer.Start();
                    BtnGifToggle.Content = "⏸ 暂停GIF";
                    BtnGifToggle.Visibility = Visibility.Visible;
                }
            }
        }

        private void GifTimer_Tick(object? sender, EventArgs e)
        {
            if (_gifFrames.Count == 0) return;
            _gifFrameIndex = (_gifFrameIndex + 1) % _gifFrames.Count;
            MainImage.Source = _gifFrames[_gifFrameIndex];
        }

        private void BtnGifToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_gifTimer.IsEnabled)
            {
                _gifTimer.Stop();
                BtnGifToggle.Content = "▶ 播放GIF";
            }
            else
            {
                _gifTimer.Start();
                BtnGifToggle.Content = "⏸ 暂停GIF";
            }
        }

        private void FitToWindow()
        {
            if (MainImage.Source == null) return;
            ImgRotate.Angle = 0;
            double scaleX = ActualWidth / MainImage.Source.Width;
            double scaleY = ActualHeight / MainImage.Source.Height;
            double scale = Math.Min(1.0, Math.Min(scaleX, scaleY) * 0.92);

            ImgScale.ScaleX = ImgScale.ScaleY = scale;
            ImgTranslate.X = (ActualWidth - MainImage.Source.Width * scale) / 2;
            ImgTranslate.Y = (ActualHeight - MainImage.Source.Height * scale) / 2;
        }

        private void Canvas_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (MainImage.Source == null || _isCroppingMode) return;
            double factor = e.Delta > 0 ? 1.15 : 1 / 1.15;
            Point mousePos = e.GetPosition(ImageCanvas);

            ImgTranslate.X = mousePos.X - (mousePos.X - ImgTranslate.X) * factor;
            ImgTranslate.Y = mousePos.Y - (mousePos.Y - ImgTranslate.Y) * factor;
            ImgScale.ScaleX *= factor;
            ImgScale.ScaleY *= factor;
        }

        private void Canvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2 && !_isCroppingMode)
            {
                if (Math.Abs(ImgScale.ScaleX - 1.0) < 0.01) FitToWindow();
                else BtnActual_Click(sender, e);
                return;
            }

            Point pos = e.GetPosition(ImageCanvas);
            if (_isCroppingMode)
            {
                _cropStart = pos;
                Canvas.SetLeft(CropRect, pos.X);
                Canvas.SetTop(CropRect, pos.Y);
                CropRect.Width = CropRect.Height = 0;
                CropRect.Visibility = Visibility.Visible;
            }
            else
            {
                _isDragging = true;
                _dragStart = pos;
                ImageCanvas.CaptureMouse();
            }
        }

        private void Canvas_MouseMove(object sender, MouseEventArgs e)
        {
            Point pos = e.GetPosition(ImageCanvas);
            if (_isCroppingMode && e.LeftButton == MouseButtonState.Pressed)
            {
                double x = Math.Min(pos.X, _cropStart.X);
                double y = Math.Min(pos.Y, _cropStart.Y);
                Canvas.SetLeft(CropRect, x);
                Canvas.SetTop(CropRect, y);
                CropRect.Width = Math.Abs(pos.X - _cropStart.X);
                CropRect.Height = Math.Abs(pos.Y - _cropStart.Y);
            }
            else if (_isDragging)
            {
                ImgTranslate.X += pos.X - _dragStart.X;
                ImgTranslate.Y += pos.Y - _dragStart.Y;
                _dragStart = pos;
            }
        }

        private void Canvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _isDragging = false;
            ImageCanvas.ReleaseMouseCapture();
        }

        private void BtnCrop_Click(object sender, RoutedEventArgs e)
        {
            if (_currentMagickImage == null) return;
            _isCroppingMode = !_isCroppingMode;
            if (_isCroppingMode)
            {
                BtnCrop.Content = "取消裁剪";
                BtnApplyCrop.Visibility = Visibility.Visible;
                ImageCanvas.Cursor = Cursors.Cross;
                InfoText.Text = "请在图片上按住鼠标左键框选裁剪区域";
            }
            else ExitCropMode();
        }

        private void ExitCropMode()
        {
            _isCroppingMode = false;
            CropRect.Visibility = Visibility.Collapsed;
            BtnCrop.Content = "裁剪";
            BtnApplyCrop.Visibility = Visibility.Collapsed;
            ImageCanvas.Cursor = Cursors.Arrow;
        }

        private void BtnApplyCrop_Click(object sender, RoutedEventArgs e)
        {
            if (_currentMagickImage == null || CropRect.Width < 5) return;

            int cropX = (int)Math.Max(0, (Canvas.GetLeft(CropRect) - ImgTranslate.X) / ImgScale.ScaleX);
            int cropY = (int)Math.Max(0, (Canvas.GetTop(CropRect) - ImgTranslate.Y) / ImgScale.ScaleY);
            int cropW = (int)Math.Min(_currentMagickImage.Width - cropX, CropRect.Width / ImgScale.ScaleX);
            int cropH = (int)Math.Min(_currentMagickImage.Height - cropY, CropRect.Height / ImgScale.ScaleY);

            if (cropW > 0 && cropH > 0)
            {
                _currentMagickImage.Crop(new MagickGeometry(cropX, cropY, (uint)cropW, (uint)cropH));
                _currentMagickImage.ResetPage();
                MainImage.Source = _currentMagickImage.ToBitmapSource();
                FitToWindow();
            }
            ExitCropMode();
        }

        private void BtnSaveAs_Click(object sender, RoutedEventArgs e)
        {
            if (_currentMagickImage == null) return;
            var sfd = new SaveFileDialog
            {
                Filter = "PNG 图片|*.png|JPG 图片|*.jpg|WEBP 图片|*.webp|BMP 位图|*.bmp",
                FileName = Path.GetFileNameWithoutExtension(_imageFiles[_currentIndex])
            };
            if (sfd.ShowDialog() == true)
            {
                _currentMagickImage.Quality = 92;
                _currentMagickImage.Write(sfd.FileName);
                InfoText.Text = $"已成功转换并保存至: {sfd.FileName}";
            }
        }

        private async void BtnBatchRename_Click(object sender, RoutedEventArgs e)
        {
            if (_imageFiles.Count == 0) return;
            var res = MessageBox.Show(
                $"确定将当前文件夹下的 {_imageFiles.Count} 张图片按顺序批量重命名为「Image_001, Image_002...」吗？",
                "批量重命名", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (res != MessageBoxResult.Yes) return;

            string dir = Path.GetDirectoryName(_imageFiles[0])!;
            var newFiles = new List<string>();
            for (int i = 0; i < _imageFiles.Count; i++)
            {
                string ext = Path.GetExtension(_imageFiles[i]);
                string newPath = Path.Combine(dir, $"Image_{(i + 1):D3}{ext}");
                if (!File.Exists(newPath))
                {
                    File.Move(_imageFiles[i], newPath);
                    newFiles.Add(newPath);
                }
                else newFiles.Add(_imageFiles[i]);
            }
            _imageFiles = newFiles;
            await ShowCurrentImageAsync();
        }

        private async void BtnOpen_Click(object sender, RoutedEventArgs e)
        {
            var ofd = new OpenFileDialog { Filter = "所有支持的图片|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp;*.psd;*.heic;*.raw;*.cr2;*.nef;*.arw;*.dng" };
            if (ofd.ShowDialog() == true) await LoadFolderAndShowAsync(ofd.FileName);
        }

        private async void BtnPrev_Click(object sender, RoutedEventArgs e)
        {
            if (_imageFiles.Count == 0) return;
            _currentIndex = (_currentIndex - 1 + _imageFiles.Count) % _imageFiles.Count;
            await ShowCurrentImageAsync();
        }

        private async void BtnNext_Click(object sender, RoutedEventArgs e)
        {
            if (_imageFiles.Count == 0) return;
            _currentIndex = (_currentIndex + 1) % _imageFiles.Count;
            await ShowCurrentImageAsync();
        }

        private void BtnActual_Click(object sender, RoutedEventArgs e)
        {
            if (MainImage.Source == null) return;
            ImgScale.ScaleX = ImgScale.ScaleY = 1.0;
            ImgTranslate.X = (ActualWidth - MainImage.Source.Width) / 2;
            ImgTranslate.Y = (ActualHeight - MainImage.Source.Height) / 2;
        }

        private void BtnFit_Click(object sender, RoutedEventArgs e) => FitToWindow();
        private void BtnRotateLeft_Click(object sender, RoutedEventArgs e) => Rotate(-90);
        private void BtnRotateRight_Click(object sender, RoutedEventArgs e) => Rotate(90);

        private void Rotate(double angle)
        {
            if (MainImage.Source == null) return;
            ImgRotate.CenterX = MainImage.Source.Width / 2;
            ImgRotate.CenterY = MainImage.Source.Height / 2;
            ImgRotate.Angle = (ImgRotate.Angle + angle) % 360;
        }

        private async void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files.Length > 0) await LoadFolderAndShowAsync(files[0]);
            }
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Left) BtnPrev_Click(sender, e);
            else if (e.Key == Key.Right || e.Key == Key.Space) BtnNext_Click(sender, e);
            else if (e.Key == Key.Escape) Close();
        }
    }
}
