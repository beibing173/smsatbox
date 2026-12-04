using System.Collections.Generic;

namespace SmsatBox.Core.Atv;

/// <summary>
/// 串口传输抽象。
///
/// 抽出来只为一件事：让 AtChannel 能被单元测试。
/// 生产用 <see cref="SerialPortTransport"/>，测试用内存假实现模拟模组回话，
/// 这样 PDU 编解码和 URC 解析都能在没插硬件时跑回归。
/// </summary>
public interface ISerialTransport : IDisposable
{
    /// <summary>串口名，如 "COM3"。</summary>
    string PortName { get; }

    bool IsOpen { get; }

    void Open();
    void Close();

    /// <summary>写入原始数据。</summary>
    void Write(string data);

    /// <summary>
    /// 读取数据到缓冲区，返回读到的字节数。
    /// 没有数据时阻塞直到超时，然后抛 <see cref="TimeoutException"/>。
    /// </summary>
    int Read(byte[] buffer, int offset, int count);
}
