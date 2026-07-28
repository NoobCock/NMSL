using NMSL.Shared.Protocol;

namespace NMSL.Server.Core;

/// <summary>
/// Abstraction over one connected client, so ServerHub can be driven by real
/// TCP connections or by in-memory fakes in tests. Send must never throw.
/// </summary>
public interface IClientChannel
{
    string RemoteName { get; }
    bool IsOpen { get; }
    void Send(IMessage message);
    void Close();
}
