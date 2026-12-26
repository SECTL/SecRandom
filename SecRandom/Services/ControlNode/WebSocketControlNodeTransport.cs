using System.Net;
using System.Net.WebSockets;
using Microsoft.Extensions.Logging;
using SECTL.Sdk;
using SecRandom.Core.Services.ControlNode;

namespace SecRandom.Services.ControlNode;

/// <summary>将 SDK 的集控传输结果映射到本机会话状态和日志。</summary>
public sealed class WebSocketControlNodeTransport(DeviceSocket socket, ILogger<WebSocketControlNodeTransport> logger)
    : IControlNodeTransport
{
    public WebSocketControlNodeTransport(ClientWebSocket client, ILogger<WebSocketControlNodeTransport> logger)
        : this(new DeviceSocket(client), logger) { }

    public string? CloseReason => socket.CloseReason;
    public int? CloseCode => socket.CloseCode;

    public async Task SendAsync(string frameJson, CancellationToken cancellationToken)
    {
        try
        {
            await socket.SendAsync(frameJson, cancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentOutOfRangeException error) when (error.ParamName == nameof(frameJson) && error.ActualValue is int bytes)
        {
            throw new ControlFrameTooLargeException("frame", bytes, DeviceSocket.MaxFrameBytes);
        }
    }

    public async Task<string?> ReceiveAsync(CancellationToken cancellationToken)
    {
        try
        {
            var frame = await socket.ReceiveAsync(cancellationToken).ConfigureAwait(false);
            if (frame is null && !string.IsNullOrWhiteSpace(CloseReason))
                logger.LogInformation("集控节点连接被对端关闭：{Code} {Reason}", CloseCode, CloseReason);
            return frame;
        }
        catch (InvalidDataException)
        {
            logger.LogWarning("集控节点收到非文本帧或内容超过 {Limit} 字节，结束连接。", DeviceSocket.MaxFrameBytes);
            return null;
        }
    }

    public ValueTask DisposeAsync() => socket.DisposeAsync();
}

/// <summary>建立节点 WebSocket 连接。v4 不在 URL 或请求头里放任何凭据。</summary>
public sealed class WebSocketControlNodeTransportFactory(ILogger<WebSocketControlNodeTransport> logger)
    : IControlNodeTransportFactory
{
    public async Task<IControlNodeTransport> ConnectAsync(
        ControlNodeConnectRequest request,
        CancellationToken cancellationToken)
    {
        if (!ControlEndpointPolicy.TryValidate(request.Endpoint, out var endpoint, out var validationError))
            throw new InvalidOperationException($"集控节点地址无效：{validationError}");

        try
        {
            var socket = await DeviceSocket.ConnectAsync(endpoint!.AbsoluteUri, cancellationToken).ConfigureAwait(false);
            return new WebSocketControlNodeTransport(socket, logger);
        }
        catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new ControlNodeConnectRejectedException(error.StatusCode.Value, error);
        }
    }
}
