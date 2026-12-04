using System.Text;

namespace SmsatBox.Core.Atv;

/// <summary>
/// 真实串口传输（System.IO.Ports）。
///
/// 参数按 ML307A 的实测值固定：
///   115200 8N1，无流控，DTR/RTS 置高。
/// ML307A 走 USB CDC 时波特率其实被忽略，但 UART 转接板必须精确，
/// 所以仍然保留 115200。
/// </summary>
public sealed class SerialPortTransport : ISerialTransport
{
    private readonly System.IO.Ports.SerialPort _port;

    public SerialPortTransport(string portName, int baudRate = 115200)
    {
        PortName = portName;
        _port = new System.IO.Ports.SerialPort(portName, baudRate,
            System.IO.Ports.Parity.None, 8, System.IO.Ports.StopBits.One)
        {
            Handshake = System.IO.Ports.Handshake.None,
            ReadTimeout = 500,
            WriteTimeout = 5000,
            DtrEnable = true,
            RtsEnable = true,
            NewLine = "\r\n",
            // 一律按 ASCII 收发；中文走 PDU 的十六进制，不走串口编码
            Encoding = Encoding.Latin1
        };
    }

    public string PortName { get; }

    public bool IsOpen => _port.IsOpen;

    public void Open() => _port.Open();

    public void Close()
    {
        if (_port.IsOpen) _port.Close();
    }

    public void Write(string data)
    {
        var bytes = Encoding.Latin1.GetBytes(data);
        _port.Write(bytes, 0, bytes.Length);
    }

    public int Read(byte[] buffer, int offset, int count) => _port.Read(buffer, offset, count);

    public void Dispose()
    {
        try { Close(); } catch { /* 已关闭 */ }
        _port.Dispose();
    }
}
