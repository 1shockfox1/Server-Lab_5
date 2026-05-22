using Filetransfer;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;


namespace Client
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        private CancellationTokenSource _cts;
        private GrpcChannel _channel;
        public MainWindow()
        {
            InitializeComponent();
        }
        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog();
            if (dialog.ShowDialog() == true)
            {
                txtFilePath.Text = dialog.FileName;
                var fi = new FileInfo(dialog.FileName);
                txtFileInfo.Text = $"Размер: {FormatSize(fi.Length)} | {fi.Name}";
            }
        }

        private async void BtnUpload_Click(object sender, RoutedEventArgs e)
        {
            var filePath = txtFilePath.Text;
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            {
                MessageBox.Show("Выберите файл!", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _cts = new CancellationTokenSource();
            btnUpload.IsEnabled = false;
            btnCancel.IsEnabled = true;
            txtPercent.Text = "0%";
            progressBar.Value = 0;
            txtStatus.Text = "Отправка...";

            try
            {
                await UploadFileAsync(filePath, _cts.Token);
            }
            catch (OperationCanceledException)
            {
                Log("❌ Отправка отменена");
                txtStatus.Text = "Отменено";
            }
            catch (Exception ex)
            {
                Log($"❌ Ошибка: {ex.Message}");
                txtStatus.Text = "Ошибка";
                MessageBox.Show(ex.Message, "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                btnUpload.IsEnabled = true;
                btnCancel.IsEnabled = false;
                _channel?.Dispose();
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
        }

        private async Task UploadFileAsync(string filePath, CancellationToken ct)
        {
            var fi = new FileInfo(filePath);
            var hash = CalcHash(filePath);
            Log($"Отправка: {fi.Name}");
            Log($"SHA256: {hash}");

            _channel = GrpcChannel.ForAddress("https://localhost:5054");
            var client = new FileTransferService.FileTransferServiceClient(_channel);
            var call = client.Upload(cancellationToken: ct);

            var sw = Stopwatch.StartNew();
            long total = fi.Length;

            // Читаем прогресс в фоне
            var progressTask = Task.Run(async () =>
            {
                await foreach (var p in call.ResponseStream.ReadAllAsync(ct))
                {
                    Dispatcher.Invoke(() =>
                    {
                        progressBar.Value = p.Percent;
                        txtPercent.Text = $"{p.Percent:F1}%";

                        var speed = p.Received / sw.Elapsed.TotalSeconds;
                        txtSpeed.Text = $"Скорость: {FormatSize((long)speed)}/s";

                        if (p.Done)
                        {
                            sw.Stop();
                            if (p.HashOk)
                            {
                                txtStatus.Text = "Готово! Хеш совпал";
                                Log("Файл успешно передан");
                            }
                            else
                            {
                                txtStatus.Text = "Хеш не совпал!";
                                Log(" Ошибка проверки хеша");
                            }
                        }
                        else
                        {
                            txtStatus.Text = $"Отправка... {FormatSize(p.Received)} / {FormatSize(total)}";
                        }
                    });
                }
            }, ct);

            // Отправляем чанки
            const int chunkSize = 64 * 1024; // 64KB
            var buffer = new byte[chunkSize];
            await using var fs = File.OpenRead(filePath);
            int read;

            while ((read = await fs.ReadAsync(buffer, 0, chunkSize, ct)) > 0)
            {
                bool isLast = fs.Position == fs.Length;
                await call.RequestStream.WriteAsync(new Chunk
                {
                    Data = ByteString.CopyFrom(buffer, 0, read),
                    FileName = fi.Name,
                    TotalSize = total,
                    IsLast = isLast,
                    Hash = isLast ? hash : ""
                }, ct);
            }

            await call.RequestStream.CompleteAsync();
            await progressTask;

            Log($"⏱️ Время: {sw.Elapsed.TotalSeconds:F2} сек");
        }

        private static string CalcHash(string path)
        {
            using var sha = SHA256.Create();
            using var s = File.OpenRead(path);
            return Convert.ToHexString(sha.ComputeHash(s)).ToLower();
        }

        private static string FormatSize(long bytes) => bytes switch
        {
            < 1024 => $"{bytes} B",
            < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
            < 1024 * 1024 * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
            _ => $"{bytes / (1024.0 * 1024 * 1024):F2} GB"
        };

        private void Log(string message)
        {
            Dispatcher.Invoke(() =>
            {
                lstLog.Items.Add($"[{DateTime.Now:HH:mm:ss}] {message}");
                if (lstLog.Items.Count > 0)
                    lstLog.ScrollIntoView(lstLog.Items[^1]);
            });
        }
    }
}