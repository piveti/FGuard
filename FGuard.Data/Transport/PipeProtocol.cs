using System.Buffers.Binary;
using System.Text.Json;
using FGuard.Core.Contracts;

namespace FGuard.Data.Transport;

public enum PipeStatus { Result, Unavailable, Incompatible, InvalidMessage, Unauthorized, UnknownOutcome, Cancelled }
public sealed record PipeReply(Guid RequestId, PipeStatus Status, RuleResult? Result = null);

internal sealed record WireRequest(int Version, string Operation, JsonElement Body);

internal static class PipeProtocol
{
    internal const int MaxBytes = 65536;
    internal static byte[] Encode(RuleRequest request)
    {
        string operation = request switch
        {
            CreateRuleRequest => "create", EditRuleRequest => "edit", DeleteRuleRequest => "delete",
            SetRuleEnabledRequest => "enabled", GetRequestResult => "result", GetRuleObservation => "observation",
            ListRulesRequest => "list",
            _ => throw new ArgumentException("Operação inválida.")
        };
        var body = JsonSerializer.SerializeToElement(request, request.GetType());
        return JsonSerializer.SerializeToUtf8Bytes(new WireRequest(RuleProtocol.Version, operation, body));
    }

    internal static RuleRequest Decode(byte[] bytes)
    {
        var envelope = JsonSerializer.Deserialize<WireRequest>(bytes) ?? throw new JsonException();
        if (envelope.Version != RuleProtocol.Version) throw new NotSupportedException();
        return envelope.Operation switch
        {
            "create" => (RuleRequest?)envelope.Body.Deserialize<CreateRuleRequest>(),
            "edit" => envelope.Body.Deserialize<EditRuleRequest>(),
            "delete" => envelope.Body.Deserialize<DeleteRuleRequest>(),
            "enabled" => envelope.Body.Deserialize<SetRuleEnabledRequest>(),
            "result" => envelope.Body.Deserialize<GetRequestResult>(),
            "observation" => envelope.Body.Deserialize<GetRuleObservation>(),
            "list" => envelope.Body.Deserialize<ListRulesRequest>(),
            _ => throw new JsonException()
        } ?? throw new JsonException();
    }

    internal static async Task<byte[]> Read(Stream stream, CancellationToken token)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        int length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length <= 0 || length > MaxBytes) throw new InvalidDataException();
        byte[] data = new byte[length];
        await stream.ReadExactlyAsync(data, token);
        return data;
    }

    internal static async Task Write(Stream stream, byte[] data, CancellationToken token)
    {
        if (data.Length == 0 || data.Length > MaxBytes) throw new InvalidDataException();
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, data.Length);
        await stream.WriteAsync(header, token);
        await stream.WriteAsync(data, token);
        await stream.FlushAsync(token);
    }
}
