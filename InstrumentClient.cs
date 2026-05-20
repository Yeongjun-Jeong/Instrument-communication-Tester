using System;
using System.Diagnostics;
using System.Net.Sockets;
using System.IO.Ports;
using System.Text;
using System.Threading.Tasks;

// 네임스페이스를 새 프로젝트 이름으로 맞춤
namespace Instrument_communication_Tester
{
    public class InstrumentClient
    {
        // .NET 8.0 문법에 맞춰 null 허용(?) 타입으로 변경하여 에러 해결
        private TcpClient? _tcpClient;
        private NetworkStream? _stream;
        private SerialPort? _serialPort;
        private Stopwatch _sw = new Stopwatch();

        public bool IsConnected =>
            (_tcpClient != null && _tcpClient.Connected) ||
            (_serialPort != null && _serialPort.IsOpen);

        public async Task<bool> ConnectTcpAsync(string ip, string port)
        {
            try
            {
                if (IsConnected) Disconnect();
                _tcpClient = new TcpClient();

                // ★ Nagle 알고리즘 비활성화 (버퍼에 담아두지 말고 즉각 전송!)
                _tcpClient.NoDelay = true;
                _tcpClient.ReceiveTimeout = 2000;
                _tcpClient.SendTimeout = 2000;

                var connectTask = _tcpClient.ConnectAsync(ip, int.Parse(port));
                if (await Task.WhenAny(connectTask, Task.Delay(3000)) == connectTask)
                {
                    _stream = _tcpClient.GetStream();
                    return true;
                }
                return false;
            }
            catch { return false; }
        }

        public bool ConnectSerial(string portName, int baudRate = 9600)
        {
            try
            {
                if (IsConnected) Disconnect();
                _serialPort = new SerialPort(portName, baudRate);
                _serialPort.Open();
                return true;
            }
            catch { return false; }
        }

        public async Task<(string rawData, long elapsedMs)> QueryPerformanceAsync(string command, bool isTcp = true)
        {
            if (!IsConnected) return ("Disconnected", -1);

            try
            {
                _sw.Restart();

                // ★ 핵심 1: 읽기가 필요한 명령어인지 확인 (명령어에 '?'가 포함되어 있는지)
                bool isReadRequired = command.Contains("?");

                // ★ 핵심 2: DAQ970A 에러(-101) 방지: \r을 빼고 \n만 붙이도록 통일!
                string finalCommand = command.TrimEnd('\r', '\n') + "\n";

                if (isTcp && _stream != null)
                {
                    byte[] sendData = Encoding.ASCII.GetBytes(finalCommand);

                    // 데이터 전송 및 강제 밀어내기
                    await _stream.WriteAsync(sendData, 0, sendData.Length);
                    await _stream.FlushAsync();

                    // ★ 핵심 3: 질문(?)이 없는 셋업 명령어는 읽기를 시도하지 않고 즉시 리턴
                    if (!isReadRequired)
                    {
                        _sw.Stop();
                        return ("OK (No Read Required)", _sw.ElapsedMilliseconds);
                    }

                    byte[] buffer = new byte[2048];

                    // 질문(?)이 있는 경우에만 무한 대기(프리징) 방지: 2초 타임아웃 적용하여 읽기
                    var readTask = _stream.ReadAsync(buffer, 0, buffer.Length);
                    if (await Task.WhenAny(readTask, Task.Delay(2000)) == readTask)
                    {
                        int bytes = await readTask;
                        _sw.Stop();

                        if (bytes == 0) return ("Error: 장비가 연결을 끊음", -1);

                        return (Encoding.ASCII.GetString(buffer, 0, bytes).Trim(), _sw.ElapsedMilliseconds);
                    }
                    else
                    {
                        _sw.Stop();
                        return ("TIMEOUT (응답 없음)", -1);
                    }
                }
                else if (!isTcp && _serialPort != null)
                {
                    _serialPort.DiscardInBuffer();
                    _serialPort.Write(finalCommand); // \n이 붙은 안전한 명령어로 전송

                    // ★ 시리얼 통신에서도 질문(?)이 없는 명령어는 즉시 리턴
                    if (!isReadRequired)
                    {
                        _sw.Stop();
                        return ("OK (No Read Required)", _sw.ElapsedMilliseconds);
                    }

                    string res = await Task.Run(() => _serialPort.ReadLine());
                    _sw.Stop();
                    return (res.Trim(), _sw.ElapsedMilliseconds);
                }
                return ("Error", -1);
            }
            catch (Exception ex)
            {
                _sw.Stop();
                return ($"Error: {ex.Message}", -1);
            }
        }

        public void Disconnect()
        {
            _stream?.Close();
            _tcpClient?.Close();
            if (_serialPort != null && _serialPort.IsOpen) _serialPort.Close();
        }
    }
}