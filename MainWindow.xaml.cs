#nullable disable
using Basler.Pylon;
using Ivi.Visa;
using Microsoft.Win32;
using OpenCvSharp;
using OpenCvSharp.WpfExtensions;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Euresys.MultiCam; // ✨ 추가
using System.Threading; // ✨ 추가

namespace Instrument_communication_Tester
{
    public partial class MainWindow : System.Windows.Window
    {
        // ==========================================
        // 1. 계측기 통신 클라이언트 및 포트 객체
        // ==========================================
        private InstrumentClient _daq = new InstrumentClient();
        private IMessageBasedSession _pressVisaSession;
        private SerialPort _timerPort = new SerialPort();
        private SerialPort _readOutPort = new SerialPort();
        private IMessageBasedSession _dmmSession;

        // ==========================================
        // 2. 타이머 객체 (고속 폴링용)
        // ==========================================
        private DispatcherTimer _daqTimer = new DispatcherTimer();
        private DispatcherTimer _pressTimer = new DispatcherTimer();
        private DispatcherTimer _flowTimer = new DispatcherTimer();
        private DispatcherTimer _readOutTimer = new DispatcherTimer();
        private DispatcherTimer _gpibTimer = new DispatcherTimer();
        private DispatcherTimer _dmmTimer = new DispatcherTimer();

        private Stopwatch _timerSw = new Stopwatch();
        private Stopwatch _readOutSw = new Stopwatch();
        private Stopwatch _dmmSw = new Stopwatch();

        private Basler.Pylon.Camera _baslerCamera = null;
        private PixelDataConverter _baslerConverter = null;

        // ==========================================
        // 4. 통신 플래그 및 카운터
        // ==========================================
        private bool _isDaqBusy = false, _isPressBusy = false, _isTimerBusy = false;
        private bool _isReadOutBusy = false, _isGpibBusy = false, _isDmmBusy = false;

        private string _timerBuffer = "", _readOutBuffer = "";

        private int _daqTotalCount = 0, _pressTotalCount = 0, _timerTotalCount = 0;
        private int _readOutTotalCount = 0, _gpibTotalCount = 0, _dmmTotalCount = 0;

        public MainWindow()
        {
            InitializeComponent();

            _daqTimer.Tick += DaqTimer_Tick;
            _pressTimer.Tick += PressTimer_Tick;
            _flowTimer.Tick += FlowTimer_Tick;
            _readOutTimer.Tick += ReadOutTimer_Tick;
            _gpibTimer.Tick += GpibTimer_Tick;
            _dmmTimer.Tick += DmmTimer_Tick;

            Log("시스템 준비 완료. 장비를 연결해 주세요.");
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                string[] ports = SerialPort.GetPortNames();
                foreach (string p in ports)
                {
                    cmbTimerPort.Items.Add(p);
                    cmbReadOutPort.Items.Add(p);
                }
                if (cmbTimerPort.Items.Count > 0) cmbTimerPort.SelectedIndex = 0;
                if (cmbReadOutPort.Items.Count > 0) cmbReadOutPort.SelectedIndex = 0;

                _timerPort.DataReceived += TimerPort_DataReceived;
                _readOutPort.DataReceived += ReadOutPort_DataReceived;
            }
            catch (Exception ex) { Log($"COM 포트 초기화 에러: {ex.Message}"); }
        }

        // ==========================================
        // [공통 유틸리티 함수 모음]
        // ==========================================
        private void Log(string message)
        {
            Dispatcher.Invoke(() => {
                if (txtLog != null) { txtLog.AppendText($"[{DateTime.Now:HH:mm:ss.fff}] {message}\r\n"); txtLog.ScrollToEnd(); }
            });
        }

        private string ParseEscapeCharacters(string input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            return input.Replace("\\r", "\r").Replace("\\n", "\n").Replace("\\t", "\t");
        }

        private void BtnSaveCurrentSeq_Click(object sender, RoutedEventArgs e)
        {
            if (MainTabControl == null) return;
            int idx = MainTabControl.SelectedIndex;
            string content = "", fileName = "";

            if (idx == 0) { content = $"=== [Setup Sequence] ===\r\n{txtDaqSequence.Text}\r\n\r\n=== [Read Sequence] ===\r\n{txtDaqReadSeq.Text}"; fileName = "DAQ970A_Seq"; }
            else if (idx == 1) { content = $"=== [Setup Sequence] ===\r\n{txtPressSequence.Text}\r\n\r\n=== [Read Sequence] ===\r\n{txtPressReadSeq.Text}"; fileName = "PACE1000_Seq"; }
            else if (idx == 2) { content = $"=== [Setup Sequence] ===\r\n{txtTimerSequence.Text}\r\n\r\n=== [Read Sequence] ===\r\n{txtTimerReadSeq.Text}"; fileName = "GNB_Seq"; }
            else if (idx == 3) { content = $"=== [Setup Sequence] ===\r\n{txtReadOutSequence.Text}\r\n\r\n=== [Read Sequence] ===\r\n{txtReadOutReadSeq.Text}"; fileName = "APC200_Seq"; }
            else if (idx == 4) { content = $"=== [Setup Sequence] ===\r\n{txtGpibSequence.Text}\r\n\r\n=== [Read Sequence] ===\r\n{txtGpibReadSeq.Text}"; fileName = "53131A_Seq"; }
            else if (idx == 5) { content = $"=== [Setup Sequence] ===\r\n{txtDmmSequence.Text}\r\n\r\n=== [Read Sequence] ===\r\n{txtDmmReadSeq.Text}"; fileName = "Keithley2001_Seq"; }
            else if (idx == 6) { content = $"=== [Vision Sequence] ===\r\n{txtCameraSequence.Text}"; fileName = "USB_Camera_Seq"; }
            else if (idx == 7) { content = $"=== [Vision Sequence] ===\r\n{txtBaslerSequence.Text}"; fileName = "Basler_Camera_Seq"; }

            if (!string.IsNullOrEmpty(content)) SaveSequenceToFile(content, fileName);
        }

        private void SaveSequenceToFile(string content, string defaultFileName)
        {
            try
            {
                SaveFileDialog sfd = new SaveFileDialog();
                sfd.Filter = "Text Files (*.txt)|*.txt|All Files (*.*)|*.*";
                sfd.FileName = $"{defaultFileName}_{DateTime.Now:yyyyMMdd_HHmm}";
                if (sfd.ShowDialog() == true)
                {
                    File.WriteAllText(sfd.FileName, content);
                    Log($"✅ 시퀀스 저장 완료: {sfd.FileName}");
                }
            }
            catch (Exception ex) { Log($"❌ 저장 실패: {ex.Message}"); }
        }

        private void AppendCommandToSequence(TextBox targetTextBox, object sender)
        {
            if (sender is Button btn && btn.Tag != null)
            {
                targetTextBox.AppendText(btn.Tag.ToString() + Environment.NewLine);
                targetTextBox.ScrollToEnd();
            }
        }

        private void SetReadCommand(TextBox targetTextBox, object sender)
        {
            if (sender is Button btn && btn.Tag != null) targetTextBox.Text = btn.Tag.ToString();
        }

        private void RemoveLastLine(TextBox tb)
        {
            if (string.IsNullOrEmpty(tb.Text)) return;
            string[] lines = tb.Text.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return;
            int count = lines.Length;
            if (string.IsNullOrEmpty(lines[count - 1]) && count > 1) count -= 2; else count -= 1;
            tb.Text = count <= 0 ? "" : string.Join(Environment.NewLine, lines, 0, count) + Environment.NewLine;
            tb.ScrollToEnd();
        }

        private void AppendRawText(TextBox tb, string text)
        {
            if (tb.Text == "Waiting...") tb.Clear();
            tb.AppendText(text);
            tb.ScrollToEnd();
        }

        #region "1. DAQ970A 로직"
        private async void BtnConnectDaq_Click(object sender, RoutedEventArgs e)
        {
            bool ok = await _daq.ConnectTcpAsync(txtDaqIp.Text, txtDaqPort.Text);
            if (ok) { var res = await _daq.QueryPerformanceAsync("*IDN?"); Log($"DAQ 연결 성공: {res.rawData}"); _daqTotalCount = 0; txtDaqCount.Text = "0"; }
            else Log("DAQ 연결 실패. IP를 확인하세요.");
        }
        private void BtnAddDaqCmd_Click(object sender, RoutedEventArgs e) { AppendCommandToSequence(txtDaqSequence, sender); }
        private void BtnAddDaqRead_Click(object sender, RoutedEventArgs e) { SetReadCommand(txtDaqReadSeq, sender); }
        private void BtnUndoDaqCmd_Click(object sender, RoutedEventArgs e) { RemoveLastLine(txtDaqSequence); }
        private async void BtnSendDaqConfig_Click(object sender, RoutedEventArgs e) { if (!_daq.IsConnected) return; await SendDaqConfigLogic(); Log("✅ DAQ 셋업 전송 완료!"); }
        private async void BtnDaqAutoSend_Click(object sender, RoutedEventArgs e)
        {
            if (!_daq.IsConnected) { btnDaqAutoSend.IsChecked = false; return; }
            if (btnDaqAutoSend.IsChecked == true && int.TryParse(txtDaqSendInterval.Text, out int ms))
            {
                btnDaqAutoSend.Content = "■ 전송 정지";
                while (btnDaqAutoSend.IsChecked == true) { if (!_daq.IsConnected) break; await SendDaqConfigLogic(); await Task.Delay(ms); }
            }
            else btnDaqAutoSend.Content = "▶ 연속 전송";
        }
        private async Task SendDaqConfigLogic()
        {
            string[] commands = txtDaqSequence.Text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string cmd in commands)
            {
                string parsedCmd = ParseEscapeCharacters(cmd.Trim());
                if (!string.IsNullOrEmpty(parsedCmd)) { await _daq.QueryPerformanceAsync(parsedCmd, true); await Task.Delay(50); }
            }
        }
        private async void BtnReadDaq_Click(object sender, RoutedEventArgs e) { if (_daq.IsConnected) await ReadDaqDataAsync(); }
        private void BtnDaqAuto_Click(object sender, RoutedEventArgs e)
        {
            if (!_daq.IsConnected) { btnDaqAuto.IsChecked = false; return; }
            if (btnDaqAuto.IsChecked == true && int.TryParse(txtDaqInterval.Text, out int ms)) { btnDaqAuto.Content = "■ 연속 정지"; _daqTimer.Interval = TimeSpan.FromMilliseconds(ms); _daqTimer.Start(); }
            else { btnDaqAuto.Content = "▶ 연속 읽기"; _daqTimer.Stop(); }
        }
        private async void DaqTimer_Tick(object sender, EventArgs e) { await ReadDaqDataAsync(); }
        private async Task ReadDaqDataAsync()
        {
            if (_isDaqBusy) return; _isDaqBusy = true;
            string readCmd = ParseEscapeCharacters(txtDaqReadSeq.Text.Trim());
            if (string.IsNullOrEmpty(readCmd)) { _isDaqBusy = false; return; }
            var result = await _daq.QueryPerformanceAsync(readCmd, true);
            if (result.elapsedMs >= 0 && !result.rawData.Contains("TIMEOUT") && !result.rawData.Contains("Error"))
            {
                string timeStr = DateTime.Now.ToString("HH:mm:ss.fff");
                string[] rawValues = result.rawData.Split(',');
                _daqTotalCount += rawValues.Length; txtDaqCount.Text = $"{_daqTotalCount:N0}"; txtDaqSpeed.Text = $"{result.elapsedMs} ms"; txtDaqTime.Text = timeStr;
                AppendRawText(txtDaqRaw, $"[{timeStr}] {result.rawData.Replace(",", ", ")}\r\n");
            }
            else if (_daqTimer.IsEnabled) { _daqTimer.Stop(); btnDaqAuto.IsChecked = false; btnDaqAuto.Content = "▶ 연속 읽기"; }
            _isDaqBusy = false;
        }
        #endregion

        #region "2. DRUCK PACE 1000 로직"
        private void BtnConnectPress_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_pressVisaSession != null)
                {
                    _pressVisaSession.Dispose();
                    _pressVisaSession = null;
                    btnPressConnect.Content = "🔗 Connect";
                    btnPressConnect.Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#3DA9FC"));
                    return;
                }

                string ip = txtPressIp.Text.Trim();
                string resourceName = $"TCPIP0::{ip}::inst0::INSTR";

                _pressVisaSession = GlobalResourceManager.Open(resourceName) as IMessageBasedSession;
                _pressVisaSession.TimeoutMilliseconds = 3000;

                btnPressConnect.Content = "🟢 VISA Connected";
                btnPressConnect.Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#2CB67D"));

                LogPress($"VISA 연결 성공: {resourceName}");
                _pressTotalCount = 0; txtPressCount.Text = "0";
            }
            catch (Exception ex)
            {
                LogPress($"VISA 접속 실패 (장비 및 NI 드라이버 확인): {ex.Message}");
            }
        }

        private void BtnAddPressCmd_Click(object sender, RoutedEventArgs e) { AppendCommandToSequence(txtPressSequence, sender); }
        private void BtnAddPressRead_Click(object sender, RoutedEventArgs e) { SetReadCommand(txtPressReadSeq, sender); }
        private void BtnUndoPressCmd_Click(object sender, RoutedEventArgs e) { RemoveLastLine(txtPressSequence); }

        private async void BtnSendPressConfig_Click(object sender, RoutedEventArgs e) { if (_pressVisaSession != null) await SendPressConfigLogic(); }

        private async void BtnPressAutoSend_Click(object sender, RoutedEventArgs e)
        {
            if (_pressVisaSession == null) { btnPressAutoSend.IsChecked = false; return; }
            if (btnPressAutoSend.IsChecked == true && int.TryParse(txtPressSendInterval.Text, out int ms))
            {
                btnPressAutoSend.Content = "■ 전송 정지";
                while (btnPressAutoSend.IsChecked == true) { if (_pressVisaSession == null) break; await SendPressConfigLogic(); await Task.Delay(ms); }
            }
            else btnPressAutoSend.Content = "▶ 연속 전송";
        }

        private async Task SendPressConfigLogic()
        {
            string[] commands = txtPressSequence.Text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string cmd in commands)
            {
                string parsedCmd = ParseEscapeCharacters(cmd.Trim());
                if (string.IsNullOrEmpty(parsedCmd)) continue;

                if (!parsedCmd.EndsWith("\n")) parsedCmd += "\n";
                _pressVisaSession.RawIO.Write(parsedCmd);
                LogPress($"[전송] {cmd.Trim()}");
                await Task.Delay(80);
            }
        }

        private async void BtnReadPress_Click(object sender, RoutedEventArgs e) { if (_pressVisaSession != null) await ReadPressDataAsync(); }

        private void BtnPressAuto_Click(object sender, RoutedEventArgs e)
        {
            if (_pressVisaSession == null) { btnPressAuto.IsChecked = false; return; }
            if (btnPressAuto.IsChecked == true && int.TryParse(txtPressInterval.Text, out int ms)) { btnPressAuto.Content = "■ 연속 정지"; _pressTimer.Interval = TimeSpan.FromMilliseconds(ms); _pressTimer.Start(); }
            else { btnPressAuto.Content = "▶ 연속 읽기"; _pressTimer.Stop(); }
        }

        private async void PressTimer_Tick(object sender, EventArgs e) { await ReadPressDataAsync(); }

        private async Task ReadPressDataAsync()
        {
            if (_isPressBusy) return; _isPressBusy = true;
            if (_pressVisaSession == null) { _isPressBusy = false; return; }

            string[] commands = txtPressReadSeq.Text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            long totalMs = 0;

            foreach (string cmd in commands)
            {
                string parsedCmd = cmd.Trim();
                if (string.IsNullOrEmpty(parsedCmd)) continue;

                string timeStr = DateTime.Now.ToString("HH:mm:ss.fff");
                var sw = Stopwatch.StartNew();

                try
                {
                    _pressVisaSession.FormattedIO.WriteLine(parsedCmd);

                    if (parsedCmd.Contains("?"))
                    {
                        string response = _pressVisaSession.FormattedIO.ReadLine().Trim();
                        response = response.Replace(":SENS:PRES", "").Trim();

                        sw.Stop();
                        totalMs += sw.ElapsedMilliseconds;
                        _pressTotalCount++;
                        AppendRawText(txtPressRaw, $"[{timeStr}] [{parsedCmd}] ➔ {response}\r\n");
                    }
                    else
                    {
                        sw.Stop();
                        await Task.Delay(30);
                    }
                }
                catch (Exception ex)
                {
                    sw.Stop();
                    AppendRawText(txtPressRaw, $"[{timeStr}] [{parsedCmd}] ❌ 에러: {ex.Message}\r\n");
                    if (_pressTimer.IsEnabled) { _pressTimer.Stop(); btnPressAuto.IsChecked = false; btnPressAuto.Content = "▶ 연속 읽기"; }
                }
            }

            if (totalMs > 0) { txtPressCount.Text = $"{_pressTotalCount:N0}"; txtPressSpeed.Text = $"{totalMs} ms"; txtPressTime.Text = DateTime.Now.ToString("HH:mm:ss.fff"); }
            _isPressBusy = false;
        }

        private void LogPress(string message) { Dispatcher.Invoke(() => { if (txtPressLog != null) { txtPressLog.AppendText($"[{DateTime.Now:HH:mm:ss.fff}] {message}\r\n"); txtPressLog.ScrollToEnd(); } }); }
        #endregion

        #region "3. GNB Counter 로직"
        private void BtnConnectTimer_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_timerPort.IsOpen) { _timerPort.Close(); btnTimerConnect.Content = "🔗 Connect"; btnTimerConnect.Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#3DA9FC")); return; }
                if (cmbTimerPort.SelectedItem == null) return;

                _timerPort.PortName = cmbTimerPort.SelectedItem.ToString();
                _timerPort.BaudRate = int.Parse(((ComboBoxItem)cmbTimerBaud.SelectedItem).Content.ToString());
                _timerPort.DataBits = 8; _timerPort.Parity = Parity.None; _timerPort.StopBits = StopBits.One; _timerPort.DtrEnable = true; _timerPort.RtsEnable = true;
                _timerPort.Open();

                btnTimerConnect.Content = "🟢 Connected";
                btnTimerConnect.Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#2CB67D"));

                _timerTotalCount = 0;
                txtTimerCount.Text = "0";
            }
            catch (Exception ex) { LogTimer($"❌ 접속 실패: {ex.Message}"); }
        }
        private void BtnAddTimerCmd_Click(object sender, RoutedEventArgs e) { AppendCommandToSequence(txtTimerSequence, sender); }
        private void BtnAddTimerRead_Click(object sender, RoutedEventArgs e) { SetReadCommand(txtTimerReadSeq, sender); }
        private void BtnUndoTimerCmd_Click(object sender, RoutedEventArgs e) { RemoveLastLine(txtTimerSequence); }
        private async void BtnSendTimerConfig_Click(object sender, RoutedEventArgs e) { if (_timerPort.IsOpen) await SendTimerConfigLogic(); }
        private async void BtnTimerAutoSend_Click(object sender, RoutedEventArgs e)
        {
            if (!_timerPort.IsOpen) { btnTimerAutoSend.IsChecked = false; return; }
            if (btnTimerAutoSend.IsChecked == true && int.TryParse(txtTimerSendInterval.Text, out int ms))
            {
                btnTimerAutoSend.Content = "■ 전송 정지";
                while (btnTimerAutoSend.IsChecked == true) { if (!_timerPort.IsOpen) break; await SendTimerConfigLogic(); await Task.Delay(ms); }
            }
            else btnTimerAutoSend.Content = "▶ 연속 전송";
        }
        private async Task SendTimerConfigLogic()
        {
            string[] commands = txtTimerSequence.Text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string cmd in commands) { SendTimerCommand(cmd.Trim()); await Task.Delay(100); }
        }
        private void SendTimerCommand(string cmdBase)
        {
            if (!_timerPort.IsOpen || string.IsNullOrEmpty(cmdBase)) return;
            int sum = 0; foreach (char c in cmdBase) sum += (int)c;
            string cs = (sum & 0xFF).ToString("X2"); _timerSw.Restart();
            _timerPort.Write("\x02" + cmdBase + cs + "\x03"); LogTimer($"[전송] {cmdBase}{cs}");
        }
        private async void BtnReadTimer_Click(object sender, RoutedEventArgs e) { if (_timerPort.IsOpen) await ReadTimerDataAsync(); }
        private void BtnTimerAuto_Click(object sender, RoutedEventArgs e)
        {
            if (!_timerPort.IsOpen) { btnTimerAuto.IsChecked = false; return; }
            if (btnTimerAuto.IsChecked == true && int.TryParse(txtTimerInterval.Text, out int ms)) { btnTimerAuto.Content = "■ 연속 정지"; _flowTimer.Interval = TimeSpan.FromMilliseconds(ms); _flowTimer.Start(); }
            else { btnTimerAuto.Content = "▶ 연속 읽기"; _flowTimer.Stop(); }
        }
        private async void FlowTimer_Tick(object sender, EventArgs e) { await ReadTimerDataAsync(); }

        private async Task ReadTimerDataAsync()
        {
            if (_isTimerBusy) return; _isTimerBusy = true;
            string[] commands = txtTimerReadSeq.Text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);

            _gnbExpectedCount = 0;
            _gnbReqHeaders.Clear();
            foreach (string cmd in commands)
            {
                string c = cmd.Trim();
                if (!string.IsNullOrEmpty(c))
                {
                    _gnbExpectedCount++;
                    if (c.StartsWith("REQ")) _gnbReqHeaders.Add(c.Replace("REQ", "").Replace(",", ""));
                    else _gnbReqHeaders.Add("Time");
                }
            }

            foreach (string cmd in commands) { SendTimerCommand(cmd.Trim()); await Task.Delay(50); }
            _isTimerBusy = false;
        }

        private string _gnbLineBuffer = "";
        private int _gnbReqCount = 0;
        private int _gnbExpectedCount = 1;
        private System.Collections.Generic.List<string> _gnbReqHeaders = new System.Collections.Generic.List<string>();

        private void TimerPort_DataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            try
            {
                string raw = _timerPort.ReadExisting();
                _timerBuffer += raw;

                while (_timerBuffer.Contains("\x03"))
                {
                    int etxIndex = _timerBuffer.IndexOf("\x03");
                    string packet = _timerBuffer.Substring(0, etxIndex + 1);
                    _timerBuffer = _timerBuffer.Substring(etxIndex + 1);

                    string clean = packet.Replace("\x02", "").Replace("\x03", "").Trim();

                    if (string.IsNullOrEmpty(clean)) continue;

                    Dispatcher.BeginInvoke(new Action(() => { ParseTimerDataSafe(clean); }), System.Windows.Threading.DispatcherPriority.Background);
                }
            }
            catch (Exception ex)
            {
                LogTimer($"[RX ERROR] 수신 에러: {ex.Message}");
            }
        }

        private void ParseTimerDataSafe(string cleanPacket)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(cleanPacket) || cleanPacket.Length < 3) return;

                string[] parts = cleanPacket.Split(',');
                string header = parts[0].Trim();

                if (header == "TRS" && _gnbReqCount > 0)
                {
                    PrintGnbLine();
                }

                string pD = "";
                string chLabel = _gnbReqCount < _gnbReqHeaders.Count ? _gnbReqHeaders[_gnbReqCount] : "?";

                if (header == "TRS" && parts.Length >= 2)
                {
                    if (double.TryParse(parts[1], out double t)) pD = $"[Time] {t / 10000.0:F3}s";
                    else pD = $"[Time] {parts[1]}";
                }
                else if (header == "CSS" && parts.Length >= 4)
                {
                    if (double.TryParse(parts[1], out double p) && double.TryParse(parts[3], out double t))
                        pD = $"[CH{chLabel}] P:{p:N0}/{t / 10000.0:F3}s";
                    else
                        pD = $"[CH{chLabel}] {parts[1]}/{parts[3]}";
                }
                else
                {
                    pD = $"[{header}] {cleanPacket.Replace(",", " ")}";
                }

                _gnbReqCount++;
                _gnbLineBuffer += pD + " | ";

                if (!_gnbReqHeaders.Contains("Time") || _gnbReqCount >= _gnbExpectedCount || _gnbReqCount >= 11)
                {
                    PrintGnbLine();
                }
            }
            catch (Exception ex)
            {
                _gnbLineBuffer += $"[에러] {ex.Message} | ";
                PrintGnbLine();
            }
        }

        private void PrintGnbLine()
        {
            _timerSw.Stop();
            string timeStr = DateTime.Now.ToString("HH:mm:ss.fff");
            _timerTotalCount++;

            txtTimerCount.Text = $"{_timerTotalCount:N0}";
            txtTimerSpeed.Text = $"{_timerSw.ElapsedMilliseconds} ms";
            txtTimerTime.Text = timeStr;

            if (txtTimerRaw.Text.Length > 10000) txtTimerRaw.Clear();

            AppendRawText(txtTimerRaw, $"[{timeStr}] {_gnbLineBuffer.TrimEnd(' ', '|')}\r\n");

            _gnbReqCount = 0;
            _gnbLineBuffer = "";
        }

        private void LogTimer(string message) { Dispatcher.Invoke(() => { if (txtTimerLog != null) { txtTimerLog.AppendText($"[{DateTime.Now:HH:mm:ss.fff}] {message}\r\n"); txtTimerLog.ScrollToEnd(); } }); }
        #endregion

        #region "4. Atovac APC 200 로직"
        private void BtnConnectReadOut_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_readOutPort.IsOpen) { _readOutPort.Close(); btnReadOutConnect.Content = "🔗 Connect"; btnReadOutConnect.Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#3DA9FC")); return; }
                if (cmbReadOutPort.SelectedItem == null) return;
                _readOutPort.PortName = cmbReadOutPort.SelectedItem.ToString(); _readOutPort.BaudRate = int.Parse(((ComboBoxItem)cmbReadOutBaud.SelectedItem).Content.ToString());
                _readOutPort.DataBits = 8; _readOutPort.Parity = Parity.None; _readOutPort.StopBits = StopBits.One; _readOutPort.DtrEnable = true; _readOutPort.RtsEnable = true;
                _readOutPort.Open(); btnReadOutConnect.Content = "🟢 Connected"; btnReadOutConnect.Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#2CB67D"));
                _readOutTotalCount = 0; txtReadOutCount.Text = "0";
            }
            catch (Exception ex) { LogReadOut($"❌ 접속 실패: {ex.Message}"); }
        }
        private void BtnAddReadOutCmd_Click(object sender, RoutedEventArgs e) { AppendCommandToSequence(txtReadOutSequence, sender); }
        private void BtnAddReadOutRead_Click(object sender, RoutedEventArgs e) { SetReadCommand(txtReadOutReadSeq, sender); }
        private void BtnUndoReadOutCmd_Click(object sender, RoutedEventArgs e) { RemoveLastLine(txtReadOutSequence); }
        private async void BtnSendReadOutConfig_Click(object sender, RoutedEventArgs e) { if (_readOutPort.IsOpen) await SendReadOutConfigLogic(); }
        private async void BtnReadOutAutoSend_Click(object sender, RoutedEventArgs e)
        {
            if (!_readOutPort.IsOpen) { btnReadOutAutoSend.IsChecked = false; return; }
            if (btnReadOutAutoSend.IsChecked == true && int.TryParse(txtReadOutSendInterval.Text, out int ms))
            {
                btnReadOutAutoSend.Content = "■ 전송 정지";
                while (btnReadOutAutoSend.IsChecked == true) { if (!_readOutPort.IsOpen) break; await SendReadOutConfigLogic(); await Task.Delay(ms); }
            }
            else btnReadOutAutoSend.Content = "▶ 연속 전송";
        }
        private async Task SendReadOutConfigLogic()
        {
            string[] commands = txtReadOutSequence.Text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string cmd in commands) { SendReadOutCommand(cmd.Trim()); await Task.Delay(100); }
        }
        private void SendReadOutCommand(string cmdBase)
        {
            if (!_readOutPort.IsOpen || string.IsNullOrEmpty(cmdBase)) return;
            string parsedCmd = ParseEscapeCharacters(cmdBase.Trim()); _readOutSw.Restart(); _readOutPort.Write(parsedCmd); LogReadOut($"[전송] {cmdBase.Trim()}");
        }
        private async void BtnReadReadOut_Click(object sender, RoutedEventArgs e) { if (_readOutPort.IsOpen) await ReadOutDataAsync(); }
        private void BtnReadOutAuto_Click(object sender, RoutedEventArgs e)
        {
            if (!_readOutPort.IsOpen) { btnReadOutAuto.IsChecked = false; return; }
            if (btnReadOutAuto.IsChecked == true && int.TryParse(txtReadOutInterval.Text, out int ms)) { btnReadOutAuto.Content = "■ 연속 정지"; _readOutTimer.Interval = TimeSpan.FromMilliseconds(ms); _readOutTimer.Start(); }
            else { btnReadOutAuto.Content = "▶ 연속 읽기"; _readOutTimer.Stop(); }
        }
        private async void ReadOutTimer_Tick(object sender, EventArgs e) { await ReadOutDataAsync(); }
        private async Task ReadOutDataAsync()
        {
            if (_isReadOutBusy) return; _isReadOutBusy = true;
            string[] commands = txtReadOutReadSeq.Text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string cmd in commands) { SendReadOutCommand(cmd.Trim()); await Task.Delay(100); }
            _isReadOutBusy = false;
        }
        private void ReadOutPort_DataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            try
            {
                _readOutBuffer += _readOutPort.ReadExisting();
                while (_readOutBuffer.Contains("\r"))
                {
                    int crIndex = _readOutBuffer.IndexOf('\r');
                    string clean = _readOutBuffer.Substring(0, crIndex).Replace("\n", "").Trim();
                    _readOutBuffer = _readOutBuffer.Substring(crIndex + 1); _readOutSw.Stop();
                    if (!string.IsNullOrEmpty(clean)) Dispatcher.Invoke(() => { ParseReadOutBoxData(clean); });
                }
            }
            catch { }
        }
        private void ParseReadOutBoxData(string packet)
        {
            string timeStr = DateTime.Now.ToString("HH:mm:ss.fff"); string pD = "";
            var matches = System.Text.RegularExpressions.Regex.Matches(packet, @"[-+]?\d*\.?\d+");
            var values = matches.Cast<System.Text.RegularExpressions.Match>().Select(m => m.Value).ToArray();
            if (packet.StartsWith("Q") && values.Length > 1) pD = $" (Flow: {string.Join(" / ", values.Skip(1))})";
            _readOutTotalCount++; txtReadOutCount.Text = $"{_readOutTotalCount:N0}"; txtReadOutSpeed.Text = $"{_readOutSw.ElapsedMilliseconds} ms"; txtReadOutTime.Text = timeStr;
            AppendRawText(txtReadOutRaw, $"[{timeStr}] {packet}{pD}\r\n");
        }
        private void LogReadOut(string message) { Dispatcher.Invoke(() => { if (txtReadOutLog != null) { txtReadOutLog.AppendText($"[{DateTime.Now:HH:mm:ss.fff}] {message}\r\n"); txtReadOutLog.ScrollToEnd(); } }); }
        #endregion

        #region "5. HP 53131A 로직 (★ 동적 타임아웃 추가)"
        private IMessageBasedSession _gpib1Session;
        private IMessageBasedSession _gpib2Session;

        private void BtnConnectGpib1_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_gpib1Session != null) { _gpib1Session.Dispose(); _gpib1Session = null; }

                string board = txtGpibBoard.Text.Trim();
                string addr = txtGpib1Addr.Text.Trim();
                string resourceName = $"GPIB{board}::{addr}::INSTR";

                _gpib1Session = GlobalResourceManager.Open(resourceName) as IMessageBasedSession;
                _gpib1Session.TimeoutMilliseconds = 5000; // 초기 접속 시에만 5초

                btnGpib1Connect.Content = "C1 🟢";
                btnGpib1Connect.Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#2CB67D"));
                LogGpib($"C1 연결 성공: {resourceName}");
                _gpibTotalCount = 0; txtGpibCount.Text = "0";
            }
            catch (Exception ex) { LogGpib($"C1 연결 실패: {ex.Message}"); }
        }

        private void BtnConnectGpib2_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_gpib2Session != null) { _gpib2Session.Dispose(); _gpib2Session = null; }

                string board = txtGpibBoard.Text.Trim();
                string addr = txtGpib2Addr.Text.Trim();
                string resourceName = $"GPIB{board}::{addr}::INSTR";

                _gpib2Session = GlobalResourceManager.Open(resourceName) as IMessageBasedSession;
                _gpib2Session.TimeoutMilliseconds = 5000;

                btnGpib2Connect.Content = "C2 🟢";
                btnGpib2Connect.Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#2CB67D"));
                LogGpib($"C2 연결 성공: {resourceName}");
            }
            catch (Exception ex) { LogGpib($"C2 연결 실패: {ex.Message}"); }
        }
        private void BtnAddGpibCmd_Click(object sender, RoutedEventArgs e) { AppendCommandToSequence(txtGpibSequence, sender); }
        private void BtnAddGpibRead_Click(object sender, RoutedEventArgs e) { SetReadCommand(txtGpibReadSeq, sender); }
        private void BtnUndoGpibCmd_Click(object sender, RoutedEventArgs e) { RemoveLastLine(txtGpibSequence); }
        private async void BtnSendGpibConfig_Click(object sender, RoutedEventArgs e) { if (_gpib1Session != null) await SendGpibConfigLogic(); }

        private async void BtnGpibAutoSend_Click(object sender, RoutedEventArgs e)
        {
            if (_gpib1Session == null) { btnGpibAutoSend.IsChecked = false; return; }
            if (btnGpibAutoSend.IsChecked == true && int.TryParse(txtGpibSendInterval.Text, out int ms))
            {
                btnGpibAutoSend.Content = "■ 전송 정지";
                while (btnGpibAutoSend.IsChecked == true) { if (_gpib1Session == null) break; await SendGpibConfigLogic(); await Task.Delay(ms); }
            }
            else btnGpibAutoSend.Content = "▶ 연속 전송";
        }

        private async Task SendGpibConfigLogic()
        {
            string[] commands = txtGpibSequence.Text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string cmd in commands)
            {
                string parsedCmd = ParseEscapeCharacters(cmd.Trim()); if (string.IsNullOrEmpty(parsedCmd)) continue;
                _gpib1Session.RawIO.Write(parsedCmd); LogGpib($"[설정] {cmd.Trim()}"); await Task.Delay(50);
            }
        }

        private async void BtnReadGpib_Click(object sender, RoutedEventArgs e) { if (_gpib1Session != null) await ReadGpibDataAsync(); }

        private void BtnGpibAuto_Click(object sender, RoutedEventArgs e)
        {
            if (_gpib1Session == null) { btnGpibAuto.IsChecked = false; return; }
            if (btnGpibAuto.IsChecked == true && int.TryParse(txtGpibInterval.Text, out int ms)) { btnGpibAuto.Content = "■ 연속 정지"; _gpibTimer.Interval = TimeSpan.FromMilliseconds(ms); _gpibTimer.Start(); }
            else { btnGpibAuto.Content = "▶ 연속 읽기"; _gpibTimer.Stop(); }
        }

        private async void GpibTimer_Tick(object sender, EventArgs e) { await ReadGpibDataAsync(); }

        private async Task ReadGpibDataAsync()
        {
            if (_isGpibBusy) return; _isGpibBusy = true;
            string readSeq = txtGpibReadSeq.Text.Trim(); if (string.IsNullOrEmpty(readSeq)) { _isGpibBusy = false; return; }
            var sw = System.Diagnostics.Stopwatch.StartNew(); string finalResult = "";
            try
            {
                // ★ [핵심] 시퀀스 창에 적힌 TIM XX 숫자를 분석하여 타임아웃 자동 조정
                int timeoutMs = 5000; // 기본 5초
                string fullSeq = txtGpibSequence.Text + "\n" + txtGpibReadSeq.Text;
                var match = System.Text.RegularExpressions.Regex.Match(fullSeq, @"TIM\s+(\d+\.?\d*)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (match.Success && double.TryParse(match.Groups[1].Value, out double sec))
                {
                    timeoutMs = (int)(sec * 1000) + 5000; // 설정된 측정 시간 + 5초 여유 버퍼
                }
                _gpib1Session.TimeoutMilliseconds = timeoutMs;

                string[] commands = readSeq.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                bool isAsyncMode = false;
                foreach (string cmd in commands)
                {
                    string parsedCmd = ParseEscapeCharacters(cmd.Trim()); if (string.IsNullOrEmpty(parsedCmd)) continue;
                    _gpib1Session.RawIO.Write(parsedCmd); if (cmd.ToUpper().Contains("*OPC")) isAsyncMode = true;
                }
                if (isAsyncMode)
                {
                    bool isReady = false;
                    while (!isReady) { _gpib1Session.RawIO.Write("*ESR?\n"); string esrStr = _gpib1Session.FormattedIO.ReadLine().Trim(); if (int.TryParse(esrStr, out int esrVal) && (esrVal & 1) == 1) isReady = true; else await Task.Delay(1000); }
                    _gpib1Session.RawIO.Write(":FETCH?\n"); finalResult = _gpib1Session.FormattedIO.ReadLine().Trim();
                }
                else if (readSeq.ToUpper().Contains("READ?") || readSeq.ToUpper().Contains("MEAS?")) finalResult = _gpib1Session.FormattedIO.ReadLine().Trim();
                sw.Stop(); string timeStr = DateTime.Now.ToString("HH:mm:ss.fff");
                _gpibTotalCount++; txtGpibCount.Text = $"{_gpibTotalCount:N0}"; txtGpibSpeed.Text = $"{sw.ElapsedMilliseconds} ms"; txtGpibTime.Text = timeStr;
                AppendRawText(txtGpibRaw, $"[{timeStr}] ➔ {finalResult} (Timeout: {timeoutMs}ms)\r\n");
            }
            catch (Exception ex) { LogGpib($"측정 오류: {ex.Message}"); if (_gpibTimer.IsEnabled) { _gpibTimer.Stop(); btnGpibAuto.IsChecked = false; btnGpibAuto.Content = "▶ 연속 읽기"; } }
            finally { _isGpibBusy = false; }
        }
        private void LogGpib(string message) { Dispatcher.Invoke(() => { if (txtGpibLog != null) { txtGpibLog.AppendText($"[{DateTime.Now:HH:mm:ss.fff}] {message}\r\n"); txtGpibLog.ScrollToEnd(); } }); }
        #endregion

        #region "6. KEITHLEY 2001 (GPIB) 로직"
        private void BtnConnectDmm_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_dmmSession != null)
                {
                    _dmmSession.Dispose();
                    _dmmSession = null;
                    btnDmmConnect.Content = "🔗 Connect";
                    btnDmmConnect.Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#3DA9FC"));
                    return;
                }

                string board = txtDmmGpibBoard.Text.Trim();
                string addr = txtDmmGpibAddr.Text.Trim();
                string resourceName = $"GPIB{board}::{addr}::INSTR";

                _dmmSession = GlobalResourceManager.Open(resourceName) as IMessageBasedSession;
                _dmmSession.TimeoutMilliseconds = 5000;

                btnDmmConnect.Content = "🟢 Connected";
                btnDmmConnect.Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#2CB67D"));

                LogDmm($"DMM 연결 성공: {resourceName}");
                _dmmTotalCount = 0; txtDmmCount.Text = "0";
            }
            catch (Exception ex) { LogDmm($"❌ 접속 실패 (VISA 드라이버 또는 장비 확인): {ex.Message}"); }
        }
        private void BtnAddDmmCmd_Click(object sender, RoutedEventArgs e) { AppendCommandToSequence(txtDmmSequence, sender); }
        private void BtnAddDmmRead_Click(object sender, RoutedEventArgs e) { SetReadCommand(txtDmmReadSeq, sender); }
        private void BtnUndoDmmCmd_Click(object sender, RoutedEventArgs e) { RemoveLastLine(txtDmmSequence); }
        private async void BtnSendDmmConfig_Click(object sender, RoutedEventArgs e) { if (_dmmSession != null) await SendDmmConfigLogic(); }

        private async void BtnDmmAutoSend_Click(object sender, RoutedEventArgs e)
        {
            if (_dmmSession == null) { btnDmmAutoSend.IsChecked = false; return; }
            if (btnDmmAutoSend.IsChecked == true && int.TryParse(txtDmmSendInterval.Text, out int ms))
            {
                btnDmmAutoSend.Content = "■ 전송 정지";
                while (btnDmmAutoSend.IsChecked == true) { if (_dmmSession == null) break; await SendDmmConfigLogic(); await Task.Delay(ms); }
            }
            else btnDmmAutoSend.Content = "▶ 연속 전송";
        }

        private async Task SendDmmConfigLogic()
        {
            string[] commands = txtDmmSequence.Text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string cmd in commands)
            {
                string parsedCmd = ParseEscapeCharacters(cmd.Trim());
                if (string.IsNullOrEmpty(parsedCmd)) continue;

                _dmmSession.RawIO.Write(parsedCmd);
                LogDmm($"[전송] {cmd.Trim()}");
                await Task.Delay(100);
            }
        }

        private async void BtnReadDmm_Click(object sender, RoutedEventArgs e) { if (_dmmSession != null) await ReadDmmDataAsync(); }

        private void BtnDmmAuto_Click(object sender, RoutedEventArgs e)
        {
            if (_dmmSession == null) { btnDmmAuto.IsChecked = false; return; }
            if (btnDmmAuto.IsChecked == true && int.TryParse(txtDmmInterval.Text, out int ms)) { btnDmmAuto.Content = "■ 연속 정지"; _dmmTimer.Interval = TimeSpan.FromMilliseconds(ms); _dmmTimer.Start(); }
            else { btnDmmAuto.Content = "▶ 연속 읽기"; _dmmTimer.Stop(); }
        }

        private async void DmmTimer_Tick(object sender, EventArgs e) { await ReadDmmDataAsync(); }

        private async Task ReadDmmDataAsync()
        {
            if (_isDmmBusy) return; _isDmmBusy = true;
            string readSeq = txtDmmReadSeq.Text.Trim();
            if (string.IsNullOrEmpty(readSeq)) { _isDmmBusy = false; return; }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            string finalResult = "";
            try
            {
                string[] commands = readSeq.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string cmd in commands)
                {
                    string parsedCmd = ParseEscapeCharacters(cmd.Trim());
                    if (string.IsNullOrEmpty(parsedCmd)) continue;

                    _dmmSession.RawIO.Write(parsedCmd);

                    if (parsedCmd.ToUpper().Contains("READ?") || parsedCmd.ToUpper().Contains("MEAS?"))
                    {
                        finalResult = _dmmSession.FormattedIO.ReadLine().Trim();
                    }
                    await Task.Delay(50);
                }
                sw.Stop();
                string timeStr = DateTime.Now.ToString("HH:mm:ss.fff");

                _dmmTotalCount++; txtDmmCount.Text = $"{_dmmTotalCount:N0}"; txtDmmSpeed.Text = $"{sw.ElapsedMilliseconds} ms"; txtDmmTime.Text = timeStr;
                AppendRawText(txtDmmRaw, $"[{timeStr}] ➔ {finalResult}\r\n");
            }
            catch (Exception ex)
            {
                LogDmm($"측정 오류: {ex.Message}");
                if (_dmmTimer.IsEnabled) { _dmmTimer.Stop(); btnDmmAuto.IsChecked = false; btnDmmAuto.Content = "▶ 연속 읽기"; }
            }
            finally { _isDmmBusy = false; }
        }

        private void LogDmm(string message) { Dispatcher.Invoke(() => { if (txtDmmLog != null) { txtDmmLog.AppendText($"[{DateTime.Now:HH:mm:ss.fff}] {message}\r\n"); txtDmmLog.ScrollToEnd(); } }); }
        #endregion

        #region "7. 아날로그 캡처보드 (MultiCam) 로직"
        private UInt32 _mcChannel;
        private MC.CALLBACK _mcCallback;
        private bool _isAnalogConnected = false;
        private Mutex _mcMutex = new Mutex();

        // ✨ 아날로그 카메라 전용 로그 함수 (7번 탭 텍스트박스 연결)
        private void LogCamera(string message)
        {
            Dispatcher.Invoke(() => {
                if (txtCameraLog != null)
                {
                    txtCameraLog.AppendText($"[{DateTime.Now:HH:mm:ss.fff}] {message}\r\n");
                    txtCameraLog.ScrollToEnd();
                }
            });
        }

        private void BtnConnectCamera_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_isAnalogConnected)
                {
                    StopCamera();
                    btnCameraConnect.Content = "🔗 Connect";
                    btnCameraConnect.Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#3DA9FC"));
                    return;
                }

                MC.OpenDriver();
                MC.Create("CHANNEL", out _mcChannel);
                MC.SetParam(_mcChannel, "DriverIndex", 0);
                MC.SetParam(_mcChannel, "Connector", "VID1"); // 💡 영상이 안 나오면 VID2로 변경

                // ✨ 방금 속성을 바꾼 NTSC.cam 파일을 찾아냅니다.
                string appPath = AppDomain.CurrentDomain.BaseDirectory;
                string camFilePath = System.IO.Path.Combine(appPath, "NTSC.cam");

                if (!System.IO.File.Exists(camFilePath))
                {
                    LogCamera($"❌ 에러: 실행 폴더에 NTSC.cam 파일이 없습니다! 경로: {camFilePath}");
                    _isAnalogConnected = false;
                    return;
                }

                MC.SetParam(_mcChannel, "CamFile", camFilePath);
                MC.SetParam(_mcChannel, "ColorFormat", "RGB24");

                _mcCallback = new MC.CALLBACK(MultiCamCallback);
                MC.RegisterCallback(_mcChannel, _mcCallback, _mcChannel);

                // 따옴표를 지우고 MC. 상수를 더해줍니다.
                MC.SetParam(_mcChannel, MC.SignalEnable + (UInt32)MC.SIG_SURFACE_FILLED, "ON");
                MC.SetParam(_mcChannel, "ChannelState", "ACTIVE");

                _isAnalogConnected = true;
                btnCameraConnect.Content = "🟢 Connected";
                btnCameraConnect.Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#2CB67D"));

                LogCamera("Euresys 캡처보드(아날로그) 연결 완료!");
            }
            catch (Exception ex)
            {
                LogCamera($"캡처보드 연결 실패: {ex.Message}");
                _isAnalogConnected = false;
            }
        }

        private void MultiCamCallback(ref MC.SIGNALINFO signalInfo)
        {
            if (signalInfo.Signal == MC.SIG_SURFACE_FILLED)
            {
                try
                {
                    if (!_mcMutex.WaitOne(100)) return;

                    UInt32 currentSurface = signalInfo.SignalInfo;
                    IntPtr bufferAddress;
                    Int32 width, height, bufferPitch;
                    Int64 hwTimeStamp; // ✨ 하드웨어 타임스탬프를 담을 변수

                    MC.GetParam(currentSurface, "SurfaceAddr", out bufferAddress);
                    MC.GetParam(_mcChannel, "ImageSizeX", out width);
                    MC.GetParam(_mcChannel, "ImageSizeY", out height);
                    MC.GetParam(currentSurface, "SurfacePitch", out bufferPitch);

                    // ✨ 보드에서 찍어준 정확한 타임스탬프(마이크로초 단위) 가져오기!
                    MC.GetParam(currentSurface, "SurfaceTimeStamp", out hwTimeStamp);

                    int bufferSize = bufferPitch * height;
                    var bitmapSource = System.Windows.Media.Imaging.BitmapSource.Create(
                        width, height, 96, 96,
                        System.Windows.Media.PixelFormats.Bgr24, null,
                        bufferAddress, bufferSize, bufferPitch);

                    bitmapSource.Freeze();

                    // ✨ 깃발이 꽂혀있으면 사진과 시간을 즉시 저장
                    if (_requestAnalogSnap)
                    {
                        _requestAnalogSnap = false; // 깃발 내리기

                        string desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                        // 파일명에 보드 시간(마이크로초)을 그대로 기록합니다.
                        string fileName = $"Capture_{DateTime.Now:HHmmss}_{hwTimeStamp}us.png";
                        string fullPath = System.IO.Path.Combine(desktopPath, fileName);

                        using (var fileStream = new System.IO.FileStream(fullPath, System.IO.FileMode.Create))
                        {
                            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmapSource));
                            encoder.Save(fileStream);
                        }

                        // 1,000,000 마이크로초 = 1초 이므로 보기 좋게 변환
                        double hwSeconds = hwTimeStamp / 1000000.0;
                        Dispatcher.Invoke(() => LogCamera($"📸 정밀 캡처 완료! (보드 가동 후 {hwSeconds:F6}초 째 프레임)"));
                    }

                    Dispatcher.Invoke(() =>
                    {
                        if (imgCameraPreview != null) imgCameraPreview.Source = bitmapSource;
                    });
                }
                catch { }
                finally { _mcMutex.ReleaseMutex(); }
            }
        }

        private void StopCamera()
        {
            try
            {
                if (_isAnalogConnected)
                {
                    MC.SetParam(_mcChannel, "ChannelState", "IDLE");
                    // 여기서도 마찬가지로 수정합니다.
                    MC.SetParam(_mcChannel, MC.SignalEnable + (UInt32)MC.SIG_SURFACE_FILLED, "OFF");
                    MC.Delete(_mcChannel);
                    MC.CloseDriver();
                    _isAnalogConnected = false;

                    Dispatcher.Invoke(() => imgCameraPreview.Source = null);
                    LogCamera("캡처보드 연결이 해제되었습니다.");
                }
            }
            catch (Exception ex) { LogCamera($"해제 오류: {ex.Message}"); }
        }

        private void BtnCameraFreeRun_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_isAnalogConnected)
                {
                    MC.SetParam(_mcChannel, "ChannelState", "ACTIVE");
                    LogCamera("▶ 영상 재생 시작 (FREE_RUN)");
                }
                else LogCamera("⚠️ 카메라가 연결되어 있지 않습니다.");
            }
            catch (Exception ex) { LogCamera($"❌ 프리런 에러: {ex.Message}"); }
        }

        private void BtnCameraStopLive_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_isAnalogConnected)
                {
                    MC.SetParam(_mcChannel, "ChannelState", "IDLE");
                    LogCamera("⏹️ 영상 일시정지 (STOP)");
                }
                else LogCamera("⚠️ 카메라가 연결되어 있지 않습니다.");
            }
            catch (Exception ex) { LogCamera($"❌ 정지 에러: {ex.Message}"); }
        }

        private void BtnCameraSnap_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_isAnalogConnected)
                {
                    _requestAnalogSnap = true; // 깃발 꽂기
                    LogCamera("📸 사진 촬영 요청됨... (다음 프레임 타임스탬프 대기 중)");
                }
                else LogCamera("⚠️ 카메라가 연결되어 있지 않습니다.");
            }
            catch (Exception ex) { LogCamera($"❌ 촬영 요청 에러: {ex.Message}"); }
        }
        private async void BtnSendCameraConfig_Click(object sender, RoutedEventArgs e)
        {
            string[] commands = txtCameraSequence.Text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);

            if (commands.Length == 0)
            {
                LogCamera("⚠️ 텍스트박스에 실행할 명령어가 없습니다.");
                return;
            }

            foreach (string cmd in commands)
            {
                string command = cmd.Trim();
                if (string.IsNullOrEmpty(command)) continue;

                if (command == "FREE_RUN") BtnCameraFreeRun_Click(null, null);
                else if (command == "STOP") BtnCameraStopLive_Click(null, null);
                else if (command == "SNAP") BtnCameraSnap_Click(null, null);
                else LogCamera($"❓ 알 수 없는 명령어: {command}");

                await Task.Delay(100);
            }
        }

        // ==========================================
        // ✨ UI 버튼 이벤트 (명령어 추가, 지우기, 연속 전송)
        // ==========================================
        private void BtnAddCameraCmd_Click(object sender, RoutedEventArgs e)
        {
            // ✨ btn.Content(한글) 대신 btn.Tag(영어 명령어)를 가져오도록 수정!
            if (sender is Button btn && btn.Tag != null)
            {
                txtCameraSequence.AppendText(btn.Tag.ToString() + "\r\n");
                txtCameraSequence.ScrollToEnd();
            }
        }

        private void BtnUndoCameraCmd_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(txtCameraSequence.Text)) return;
            var lines = txtCameraSequence.Text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            if (lines.Count > 0)
            {
                lines.RemoveAt(lines.Count - 1);
                txtCameraSequence.Text = string.Join("\r\n", lines) + (lines.Count > 0 ? "\r\n" : "");
                txtCameraSequence.SelectionStart = txtCameraSequence.Text.Length;
            }
        }

        private DispatcherTimer _cameraTimer = new DispatcherTimer();

        private void BtnCameraAutoSend_Click(object sender, RoutedEventArgs e)
        {
            _cameraTimer.Tick -= CameraTimer_Tick;
            _cameraTimer.Tick += CameraTimer_Tick;

            if (btnCameraAutoSend.IsChecked == true)
            {
                if (int.TryParse(txtCameraSendInterval.Text, out int interval))
                {
                    _cameraTimer.Interval = TimeSpan.FromMilliseconds(interval);
                    _cameraTimer.Start();
                    btnCameraAutoSend.Content = "⏹ 중지";
                    LogCamera("아날로그 카메라 시퀀스 연속 전송 시작");
                }
            }
            else
            {
                _cameraTimer.Stop();
                btnCameraAutoSend.Content = "▶ 연속 전송";
                LogCamera("아날로그 카메라 시퀀스 연속 전송 중지");
            }
        }

        private void CameraTimer_Tick(object sender, EventArgs e)
        {
            BtnSendCameraConfig_Click(null, null);
        }
        #endregion

        #region "8. Basler Camera (a2A1920) 로직"
        private WriteableBitmap _writeableBitmap = null;
        private byte[] _baslerPixelBuffer = null;
        private readonly object _baslerBufferLock = new object();

        private long _startHardwareTime = 0;
        private long _endHardwareTime = 0;
        private bool _requestStartSnap = false;
        private bool _requestEndSnap = false;

        private bool _requestAnalogSnap = false;

        private void BtnConnectBasler_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_baslerCamera != null && _baslerCamera.IsOpen)
                {
                    _baslerCamera.StreamGrabber.ImageGrabbed -= StreamGrabber_ImageGrabbed;
                    _baslerCamera.StreamGrabber.Stop();
                    _baslerCamera.Close();
                    _baslerCamera.Dispose();
                    _baslerCamera = null;
                    _writeableBitmap = null;

                    btnBaslerConnect.Content = "🔗 Connect";
                    btnBaslerConnect.Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#3DA9FC"));
                    LogBasler("Basler 카메라 연결 종료.");
                    return;
                }

                if (_baslerCamera != null)
                {
                    _baslerCamera.StreamGrabber.ImageGrabbed -= StreamGrabber_ImageGrabbed;
                    _baslerCamera.Dispose();
                    _baslerCamera = null;
                }

                _baslerCamera = new Basler.Pylon.Camera();
                _baslerCamera.StreamGrabber.ImageGrabbed += StreamGrabber_ImageGrabbed;
                _baslerCamera.Open();

                if (_baslerConverter == null) _baslerConverter = new PixelDataConverter();
                _baslerConverter.OutputPixelFormat = PixelType.BGRA8packed;

                LogBasler($"✅ 접속 성공: {_baslerCamera.CameraInfo[CameraInfoKey.ModelName]}");

                btnBaslerConnect.Content = "🟢 Connected";
                btnBaslerConnect.Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#2CB67D"));

                BtnBaslerFreeRun_Click(null, null);
            }
            catch (Exception ex)
            {
                LogBasler($"❌ 접속 에러: {ex.Message}");
                if (_baslerCamera != null)
                {
                    _baslerCamera.StreamGrabber.ImageGrabbed -= StreamGrabber_ImageGrabbed;
                    _baslerCamera.Dispose();
                    _baslerCamera = null;
                }
            }
        }

        private void BtnAddBaslerCmd_Click(object sender, RoutedEventArgs e) { AppendCommandToSequence(txtBaslerSequence, sender); }
        private void BtnUndoBaslerCmd_Click(object sender, RoutedEventArgs e) { RemoveLastLine(txtBaslerSequence); }
        private async void BtnSendBaslerConfig_Click(object sender, RoutedEventArgs e) { await SendBaslerConfigLogic(); }

        private async void BtnBaslerAutoSend_Click(object sender, RoutedEventArgs e)
        {
            if (btnBaslerAutoSend.IsChecked == true && int.TryParse(txtBaslerSendInterval.Text, out int ms))
            {
                btnBaslerAutoSend.Content = "■ 전송 정지";
                while (btnBaslerAutoSend.IsChecked == true) { await SendBaslerConfigLogic(); await Task.Delay(ms); }
            }
            else btnBaslerAutoSend.Content = "▶ 연속 전송";
        }

        private async Task SendBaslerConfigLogic()
        {
            string[] commands = txtBaslerSequence.Text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string cmd in commands)
            {
                string parsedCmd = ParseEscapeCharacters(cmd.Trim());
                if (string.IsNullOrEmpty(parsedCmd)) continue;
                LogBasler($"[시퀀스 명령 전송] {parsedCmd}");

                if (parsedCmd == "FREE_RUN") BtnBaslerFreeRun_Click(null, null);
                else if (parsedCmd == "HW_TRIG") BtnBaslerHwTrigger_Click(null, null);
                else if (parsedCmd == "SW_TRIG") BtnBaslerSwTrigger_Click(null, null);
                else if (parsedCmd == "SNAP") BtnBaslerSnap_Click(null, null);
                else if (parsedCmd == "MEAS_START") BtnBaslerMeasureStart_Click(null, null);
                else if (parsedCmd == "MEAS_STOP") BtnBaslerMeasureStop_Click(null, null);

                await Task.Delay(100);
            }
        }

        private void BtnBaslerMeasureStart_Click(object sender, RoutedEventArgs e)
        {
            _startHardwareTime = 0;
            _endHardwareTime = 0;
            _requestStartSnap = true;
            LogBasler("🚀 [정밀 측정 준비] 다음 프레임을 시작점(T1)으로 캡처합니다.");
        }

        private void BtnBaslerMeasureStop_Click(object sender, RoutedEventArgs e)
        {
            _requestEndSnap = true;
            LogBasler("🛑 [정밀 측정 종료 준비] 다음 프레임을 종료점(T2)으로 캡처합니다.");
        }

        private void BtnBaslerHwTrigger_Click(object sender, RoutedEventArgs e)
        {
            if (_baslerCamera == null || !_baslerCamera.IsOpen) return;
            try
            {
                _baslerCamera.StreamGrabber.Stop();
                _baslerCamera.Parameters[PLCamera.TriggerMode].SetValue(PLCamera.TriggerMode.On);
                _baslerCamera.Parameters[PLCamera.TriggerSource].SetValue(PLCamera.TriggerSource.Line1);
                _baslerCamera.Parameters[PLCamera.TriggerActivation].SetValue(PLCamera.TriggerActivation.RisingEdge);
                _baslerCamera.StreamGrabber.Start(GrabStrategy.OneByOne, GrabLoop.ProvidedByStreamGrabber);
                LogBasler("⚡ [하드웨어 트리거 모드 ON] 외부 신호를 기다립니다...");
            }
            catch (Exception ex) { LogBasler($"트리거 설정 실패: {ex.Message}"); }
        }

        private void BtnBaslerFreeRun_Click(object sender, RoutedEventArgs e)
        {
            if (_baslerCamera == null || !_baslerCamera.IsOpen) return;
            try
            {
                _baslerCamera.StreamGrabber.Stop();
                _baslerCamera.Parameters[PLCamera.TriggerMode].SetValue(PLCamera.TriggerMode.Off);
                _baslerCamera.StreamGrabber.Start(GrabStrategy.OneByOne, GrabLoop.ProvidedByStreamGrabber);
                LogBasler("▶ [연속 촬영 모드] 실시간 영상을 표시합니다.");
            }
            catch (Exception ex) { LogBasler($"설정 실패: {ex.Message}"); }
        }

        private void BtnBaslerSwTrigger_Click(object sender, RoutedEventArgs e)
        {
            if (_baslerCamera == null || !_baslerCamera.IsOpen) return;
            try
            {
                if (_baslerCamera.StreamGrabber.IsGrabbing) _baslerCamera.StreamGrabber.Stop();

                _baslerCamera.Parameters[PLCamera.TriggerMode].SetValue(PLCamera.TriggerMode.On);
                _baslerCamera.Parameters[PLCamera.TriggerSource].SetValue(PLCamera.TriggerSource.Software);
                _baslerCamera.StreamGrabber.Start(GrabStrategy.OneByOne, GrabLoop.ProvidedByStreamGrabber);

                if (_baslerCamera.WaitForFrameTriggerReady(1000, TimeoutHandling.ThrowException))
                {
                    _baslerCamera.ExecuteSoftwareTrigger();
                    LogBasler("📸 소프트웨어 강제 트리거 발사!");
                }
            }
            catch (Exception ex) { LogBasler($"SW 트리거 실패: {ex.Message}"); }
        }

        private void StreamGrabber_ImageGrabbed(object sender, ImageGrabbedEventArgs e)
        {
            try
            {
                IGrabResult grabResult = e.GrabResult;
                if (grabResult.GrabSucceeded)
                {
                    long currentHwTime = grabResult.Timestamp;

                    bool isStartFrame = false;
                    bool isEndFrame = false;

                    if (_requestStartSnap)
                    {
                        _startHardwareTime = currentHwTime;
                        _requestStartSnap = false;
                        isStartFrame = true;
                    }
                    else if (_requestEndSnap)
                    {
                        _endHardwareTime = currentHwTime;
                        _requestEndSnap = false;
                        isEndFrame = true;
                    }

                    int width = grabResult.Width;
                    int height = grabResult.Height;
                    int stride = width * 4;
                    int bufferSize = stride * height;

                    lock (_baslerBufferLock)
                    {
                        if (_baslerPixelBuffer == null || _baslerPixelBuffer.Length != bufferSize)
                        {
                            _baslerPixelBuffer = new byte[bufferSize];
                        }

                        _baslerConverter.OutputPixelFormat = PixelType.BGRA8packed;
                        _baslerConverter.Convert(_baslerPixelBuffer, grabResult);
                    }

                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_writeableBitmap == null || _writeableBitmap.PixelWidth != width || _writeableBitmap.PixelHeight != height)
                        {
                            _writeableBitmap = new WriteableBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                            if (imgBaslerPreview != null) imgBaslerPreview.Source = _writeableBitmap;
                        }

                        lock (_baslerBufferLock)
                        {
                            _writeableBitmap.WritePixels(new Int32Rect(0, 0, width, height), _baslerPixelBuffer, stride, 0);
                        }

                        if (isStartFrame)
                        {
                            SaveWriteableBitmap($"MEAS_START_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
                            LogBasler($"📸 [시작점 캡처] 바탕화면 저장 완료 (HW Time: {_startHardwareTime})");
                        }
                        else if (isEndFrame)
                        {
                            SaveWriteableBitmap($"MEAS_STOP_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
                            double exactDiffSeconds = (_endHardwareTime - _startHardwareTime) / 1000000000.0;
                            LogBasler($"📸 [종료점 캡처] 바탕화면 저장 완료. ⏱️ 총 소요시간: {exactDiffSeconds:F6} 초");
                        }

                    }), System.Windows.Threading.DispatcherPriority.Render);
                }
            }
            catch (Exception ex)
            {
                Dispatcher.BeginInvoke(new Action(() => LogBasler($"영상 스트리밍 에러: {ex.Message}")));
            }
            finally
            {
                e.DisposeGrabResultIfClone();
            }
        }

        private void BtnBaslerSnap_Click(object sender, RoutedEventArgs e)
        {
            if (_writeableBitmap == null)
            {
                LogBasler("저장할 이미지가 화면에 없습니다. 카메라 스트리밍을 먼저 시작해주세요.");
                return;
            }
            SaveWriteableBitmap($"Basler_SNAP_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            LogBasler("📸 일반 스냅 사진이 바탕화면에 저장되었습니다.");
        }

        private void SaveWriteableBitmap(string fileName)
        {
            try
            {
                string desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                string fullPath = System.IO.Path.Combine(desktopPath, fileName);

                using (FileStream fileStream = new FileStream(fullPath, FileMode.Create))
                {
                    BitmapEncoder encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(_writeableBitmap));
                    encoder.Save(fileStream);
                }
            }
            catch (Exception ex)
            {
                LogBasler($"사진 파일 저장 에러: {ex.Message}");
            }
        }

        private void LogBasler(string message) { Dispatcher.Invoke(() => { if (txtBaslerLog != null) { txtBaslerLog.AppendText($"[{DateTime.Now:HH:mm:ss.fff}] {message}\r\n"); txtBaslerLog.ScrollToEnd(); } }); }
        #endregion

        // ★ 통합 메모리 정리 (프로그램 종료 시)
        // ★ 통합 메모리 정리 (프로그램 종료 시)
        protected override void OnClosed(EventArgs e)
        {
            try
            {
                _daqTimer.Stop(); _pressTimer.Stop(); _flowTimer.Stop(); _readOutTimer.Stop(); _gpibTimer.Stop(); _dmmTimer.Stop();

                _daq.Disconnect();
                if (_pressVisaSession != null) _pressVisaSession.Dispose();

                if (_timerPort != null && _timerPort.IsOpen) _timerPort.Close();
                if (_readOutPort != null && _readOutPort.IsOpen) _readOutPort.Close();

                if (_dmmSession != null) _dmmSession.Dispose();

                if (_gpib1Session != null) _gpib1Session.Dispose();
                if (_gpib2Session != null) _gpib2Session.Dispose();

                StopCamera();

                if (_baslerCamera != null)
                {
                    _baslerCamera.StreamGrabber.ImageGrabbed -= StreamGrabber_ImageGrabbed;
                    if (_baslerCamera.IsOpen) _baslerCamera.Close();
                    _baslerCamera.Dispose();
                }
            }
            catch { }

            base.OnClosed(e);

            // ✨ [핵심] 윈도우 백그라운드 유령 프로세스까지 강제로 완전 종료!
            Environment.Exit(0);
        }
    }
}