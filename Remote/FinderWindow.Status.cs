using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace LuminaControl.Remote;

public sealed partial class FinderWindow
{
    private void SyncPairVisibility()
    {
        bool hasRoom = !string.IsNullOrWhiteSpace(_remote.Config.FinderRoomKey);
        _pairCard.Visibility = _showPairEditor || !hasRoom ? Visibility.Visible : Visibility.Collapsed;
        _consolePanel.Visibility = hasRoom ? Visibility.Visible : Visibility.Collapsed;
        _togglePairBtn.Visibility = hasRoom ? Visibility.Visible : Visibility.Collapsed;
        _togglePairBtn.Content = _showPairEditor ? "Скрыть" : "Сменить код";
    }

    private async Task DispatchAsync(string cmd, int durationSec = 5, string? message = null, string? phone = null)
    {
        _toastLabel.Text = "Отправка команды...";
        var (localSent, cloudSent, err) = await _remote.Finder.SendCommandAsync(cmd, durationSec, message, phone);
        if (localSent || cloudSent)
        {
            var via = localSent && cloudSent ? "Wi-Fi + Облако" : (localSent ? "Wi-Fi" : "Облако");
            _toastLabel.Text = $"Команда выполнена через {via}.";
        }
        else
        {
            _toastLabel.Text = $"Ошибка: {err}";
        }
        await Task.Delay(700);
        await RefreshCloudStatusAsync();
    }

    private async Task RefreshCloudStatusAsync()
    {
        SyncPairVisibility();
        var st = await _remote.Finder.FetchCloudStatusAsync();
        if (!st.HasRoom)
        {
            _deviceNameLabel.Text = "Телефон не привязан";
            _deviceMetaLabel.Text = st.LastError;
            _deviceDot.Fill = Styles.BrushTextMuted;
            return;
        }

        _deviceNameLabel.Text = st.DeviceName;
        _batteryBadge.Text = st.BatteryPct >= 0 ? $"{st.BatteryPct}%" : "—%";

        if (st.Ringing)
        {
            _deviceDot.Fill = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
            _ringBtn.Visibility = Visibility.Collapsed;
            _stopBtn.Visibility = Visibility.Visible;
        }
        else
        {
            _deviceDot.Fill = st.Online
                ? new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E))
                : Styles.BrushTextMuted;
            _ringBtn.Visibility = Visibility.Visible;
            _stopBtn.Visibility = Visibility.Collapsed;
        }

        _audioStreaming = st.AudioStreaming;
        _autoCapture = st.AutoCaptureEnabled;
        _streamAudioBtn.Content = st.AudioStreaming ? $"Стоп поток (#{st.AudioStreamChunks})" : "Поток аудио (15с)";
        _archiveBtn.Content = $"Архив ({st.ArchivedFilesCount})";
        _autoCapBtn.Content = st.AutoCaptureEnabled ? "Авто-фото: ВКЛ" : "Авто-фото: ВЫКЛ";

        string when = st.UpdatedAtMs > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(st.UpdatedAtMs).ToLocalTime().ToString("HH:mm:ss")
            : "нет отклика";
        var active = new List<string>();
        if (st.Ringing) active.Add("Сирена");
        if (st.AudioRecording) active.Add($"Запись {st.AudioDurationSec}с");
        if (st.AudioStreaming) active.Add($"Поток #{st.AudioStreamChunks}");
        if (st.CameraBusy) active.Add("Камера");
        if (st.AutoCaptureEnabled) active.Add("Авто-фото");
        string netLabel = active.Count > 0
            ? $"Активно: {string.Join(" · ", active)}"
            : (st.Online ? "В сети" : $"Обновлено в {when}");
        string errNote = !string.IsNullOrWhiteSpace(st.LastError)
            ? st.LastError
            : (!st.OverlayPermitted ? "Нет права «Поверх окон» в LuminaMobile" : "");
        _deviceMetaLabel.Text = string.IsNullOrWhiteSpace(errNote)
            ? netLabel
            : $"{netLabel} · {errNote}";

        if (st.HasLocation)
        {
            _hasCoords = true;
            _lastLat = st.Lat;
            _lastLng = st.Lng;
            string prov = string.IsNullOrWhiteSpace(st.Provider) ? "" : $" · {st.Provider}";
            string locTime = st.LocationTimestampMs > 0
                ? $" · {DateTimeOffset.FromUnixTimeMilliseconds(st.LocationTimestampMs).ToLocalTime():HH:mm:ss}"
                : "";
            _locLabel.Text = $"GPS: {st.Lat:F6}, {st.Lng:F6} (±{Math.Round(st.AccuracyM)} м{prov}{locTime})";
            _locLabel.Foreground = Styles.BrushText;
            _openMapBtn.Visibility = Visibility.Visible;
        }

        _msgStateLabel.Text = st.LockMessageActive ? "На экране" : "Скрыто";
        _msgStateLabel.Foreground = st.LockMessageActive
            ? new SolidColorBrush(Color.FromRgb(0x86, 0xEF, 0xAC))
            : Styles.BrushTextMuted;

        if (!string.IsNullOrWhiteSpace(st.ReplyText))
        {
            string rTime = st.ReplyTimestampMs > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(st.ReplyTimestampMs).ToLocalTime().ToString("HH:mm:ss")
                : "";
            _replyLabel.Text = string.IsNullOrEmpty(rTime)
                ? $"Ответ с телефона: {st.ReplyText}"
                : $"Ответ ({rTime}): {st.ReplyText}";
            _replyLabel.Visibility = Visibility.Visible;
        }
        else
        {
            _replyLabel.Visibility = Visibility.Collapsed;
        }
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }
}
