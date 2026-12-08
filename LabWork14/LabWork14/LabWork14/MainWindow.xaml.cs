using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace LabWork14
{
    public partial class MainWindow : Window
    {
        private TcpClient _client;
        private NetworkStream _stream;
        private byte[] _aesKey;
        private bool _isConnected = false;

        public MainWindow()
        {
            InitializeComponent();
        }

        private void Log(string message)
        {
            Dispatcher.Invoke(() =>
            {
                txtChat.AppendText(message + Environment.NewLine);
                txtChat.ScrollToEnd();
            });
        }

        private void LockButtons()
        {
            btnServer.IsEnabled = false;
            btnClient.IsEnabled = false;
        }

        private async Task SendPacketAsync(byte[] data)
        {
            byte[] lengthPrefix = BitConverter.GetBytes(data.Length);
            await _stream.WriteAsync(lengthPrefix, 0, 4);
            await _stream.WriteAsync(data, 0, data.Length);
        }

        private async Task<byte[]> ReceivePacketAsync()
        {
            byte[] lengthPrefix = await ReadExactAsync(4);
            if (lengthPrefix == null) return null;
            int length = BitConverter.ToInt32(lengthPrefix, 0);
            return await ReadExactAsync(length);
        }

        private async Task<byte[]> ReadExactAsync(int count)
        {
            byte[] buffer = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int read = await _stream.ReadAsync(buffer, offset, count - offset);
                if (read == 0) return null;
                offset += read;
            }
            return buffer;
        }

        private async void BtnServer_Click(object sender, RoutedEventArgs e)
        {
            LockButtons();
            this.Title = "Мессенджер — СЕРВЕР";
            int port = int.Parse(txtPort.Text);

            try
            {
                Log("[Система] Генерация ключей RSA...");
                using RSA rsa = RSA.Create(2048);
                byte[] publicKeyBytes = rsa.ExportSubjectPublicKeyInfo();

                TcpListener listener = new TcpListener(IPAddress.Parse(txtIp.Text), port);
                listener.Start();
                Log($"[Система] Сервер запущен на порту {port}. Ожидание...");

                _client = await listener.AcceptTcpClientAsync();
                _stream = _client.GetStream();
                Log("[Система] Клиент подключился.");

                await SendPacketAsync(publicKeyBytes);
                Log("[RSA] Публичный ключ отправлен клиенту.");

                byte[] encryptedAesKey = await ReceivePacketAsync();
                _aesKey = rsa.Decrypt(encryptedAesKey, RSAEncryptionPadding.OaepSHA256);
                Log("[RSA -> AES] Ключ AES расшифрован приватным ключом.");

                EnableChat();
                await ReceiveLoopAsync();
            }
            catch (Exception ex)
            {
                Log($"[Ошибка] {ex.Message}");
            }
        }

        private async void BtnClient_Click(object sender, RoutedEventArgs e)
        {
            LockButtons();
            this.Title = "Мессенджер — КЛИЕНТ";
            string ip = txtIp.Text;
            int port = int.Parse(txtPort.Text);

            try
            {
                _client = new TcpClient();
                await _client.ConnectAsync(ip, port);
                _stream = _client.GetStream();
                Log($"[Система] Подключено к {ip}:{port}");

                byte[] publicKeyBytes = await ReceivePacketAsync();
                using RSA rsa = RSA.Create();
                rsa.ImportSubjectPublicKeyInfo(publicKeyBytes, out _);
                Log("[RSA] Получен публичный ключ сервера.");

                using (Aes aes = Aes.Create())
                {
                    aes.KeySize = 256;
                    aes.GenerateKey();
                    _aesKey = aes.Key;
                }

                byte[] encryptedAesKey = rsa.Encrypt(_aesKey, RSAEncryptionPadding.OaepSHA256);
                await SendPacketAsync(encryptedAesKey);
                Log("[AES -> RSA] Ключ AES зашифрован и отправлен серверу.");

                EnableChat();
                await ReceiveLoopAsync();
            }
            catch (Exception ex)
            {
                Log($"[Ошибка] {ex.Message}");
            }
        }

        private void EnableChat()
        {
            _isConnected = true;
            txtMessage.IsEnabled = true;
            btnSend.IsEnabled = true;
            Log("--- Канал AES-256 установлен ---\n");
        }

        private void TxtMessage_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) SendMessage();
        }

        private void BtnSend_Click(object sender, RoutedEventArgs e)
        {
            SendMessage();
        }

        private async void SendMessage()
        {
            string plainText = txtMessage.Text.Trim();
            if (string.IsNullOrEmpty(plainText) || !_isConnected) return;

            try
            {
                byte[] encryptedPacket = EncryptAes(plainText, _aesKey);
                await SendPacketAsync(encryptedPacket);

                Log($"Вы: {plainText}");
                txtMessage.Clear();
            }
            catch (Exception ex)
            {
                Log($"[Ошибка отправки] {ex.Message}");
            }
        }

        private async Task ReceiveLoopAsync()
        {
            while (_isConnected)
            {
                try
                {
                    byte[] packet = await ReceivePacketAsync();
                    if (packet == null)
                    {
                        Log("[Система] Собеседник отключился.");
                        _isConnected = false;
                        break;
                    }

                    string hexPreview = BitConverter.ToString(packet).Replace("-", "");
                    if (hexPreview.Length > 32) hexPreview = hexPreview.Substring(0, 32) + "...";

                    string decryptedText = DecryptAes(packet, _aesKey);
                    Log($"[AES: {hexPreview}]");
                    Log($"Собеседник: {decryptedText}");
                }
                catch (Exception ex)
                {
                    Log($"[Ошибка приема] {ex.Message}");
                    break;
                }
            }
        }

        private byte[] EncryptAes(string plainText, byte[] key)
        {
            using Aes aes = Aes.Create();
            aes.Key = key;
            aes.GenerateIV();

            using MemoryStream ms = new MemoryStream();
            ms.Write(aes.IV, 0, aes.IV.Length);

            using (CryptoStream cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write))
            using (StreamWriter sw = new StreamWriter(cs, Encoding.UTF8))
            {
                sw.Write(plainText);
            }
            return ms.ToArray();
        }

        private string DecryptAes(byte[] cipherData, byte[] key)
        {
            using Aes aes = Aes.Create();
            aes.Key = key;

            byte[] iv = new byte[16];
            Array.Copy(cipherData, 0, iv, 0, 16);
            aes.IV = iv;

            using MemoryStream ms = new MemoryStream(cipherData, 16, cipherData.Length - 16);
            using CryptoStream cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Read);
            using StreamReader sr = new StreamReader(cs, Encoding.UTF8);
            return sr.ReadToEnd();
        }
    }
}
