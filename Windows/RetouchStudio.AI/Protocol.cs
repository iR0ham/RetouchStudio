using System.Text.Json.Nodes;

namespace RetouchStudio.AI;

/// <summary>Protocol 2 constants shared by the Windows worker and its tests.</summary>
public static class Protocol
{
    public const int ProtocolVersion = 2;
    public const string ContractVersion = "1";
    public const int MaxFrameBytes = 1024 * 1024;

    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;
    // Additive in contract 1: a capability this adapter or platform does not
    // provide. Maps to E_UNSUPPORTED on the host.
    public const int Unsupported = -32020;
    // Worker-range codes keep the shared numeric meanings from the macOS
    // protocol: E_MODEL_MISSING, E_CANCELLED, E_INVALID_INPUT (PATH_DENIED
    // family) and E_MODEL_UNVERIFIED (CHECKSUM_MISMATCH family).
    public const int ModelMissing = -32011;
    public const int Cancelled = -32014;
    public const int PathDenied = -32015;
    public const int ModelUnverified = -32019;

    public static JsonObject Success(JsonNode? id, JsonObject result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["contractVersion"] = ContractVersion,
        ["result"] = result,
    };

    public static JsonObject Failure(JsonNode? id, int code, string message,
        JsonObject? data = null)
    {
        var error = new JsonObject { ["code"] = code, ["message"] = message };
        if (data is not null) error["data"] = data;
        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id?.DeepClone(),
            ["contractVersion"] = ContractVersion,
            ["error"] = error,
        };
    }
}
