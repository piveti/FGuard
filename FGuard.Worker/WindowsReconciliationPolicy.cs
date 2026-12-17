using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using FGuard.Core.Models;
using FGuard.Data;
using FGuard.Data.Reconciliation;

// Local configuration only. Domain policy and execution enforcement are not verified here.
internal sealed class WindowsReconciliationPolicy : IReconciliationPolicy
{
    private static readonly string Script = Path.Combine(AppContext.BaseDirectory, "Reconcile.ps1");

    public async Task<PolicyView> ReadAsync(CancellationToken token)
    {
        string json;
        try { json = await PolicyCommand.RunAsync(Script, "{\"action\":\"list\"}", token); }
        catch (IOException ex) when (ex.Message.Contains("Exige administrador.", StringComparison.Ordinal) ||
            ex.Message.Contains("Proprietário inseguro.", StringComparison.Ordinal) ||
            ex.Message.Contains("Armazenamento gravável", StringComparison.Ordinal))
        {
            throw new PolicyFailure("Acesso à política local recusado.", true);
        }
        try
        {
            using var result = JsonDocument.Parse(json);
            using var reader = XmlReader.Create(new StringReader(result.RootElement.GetProperty("policy").GetString()!),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var xml = XDocument.Load(reader);
            var collection = xml.Root?.Elements("RuleCollection").SingleOrDefault(e => (string?)e.Attribute("Type") == "Exe");
            if (xml.Root?.Name != "AppLockerPolicy") throw new InvalidDataException();
            var owned = new List<ManagedPolicyRule>();
            foreach (var node in result.RootElement.GetProperty("owned").EnumerateArray())
            {
                using var fragment = XmlReader.Create(new StringReader(node.GetString()!),
                    new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                var rule = XElement.Load(fragment);
                if (rule.Name != "FilePathRule" || (string?)rule.Attribute("Action") != "Deny" ||
                    (string?)rule.Attribute("Description") != "FGuard managed rule v1" ||
                    !Guid.TryParse((string?)rule.Attribute("Id"), out var id) ||
                    !string.Equals((string?)rule.Attribute("Name"), "FGuard.Managed." + id, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
                var conditions = rule.Element("Conditions")?.Elements().ToArray();
                if (conditions?.Length != 1 || conditions[0].Name != "FilePathCondition" ||
                    rule.Element("Exceptions") is not null) throw new InvalidDataException();
                string? sid = (string?)rule.Attribute("UserOrGroupSid"), path = (string?)conditions[0].Attribute("Path");
                if (string.IsNullOrWhiteSpace(sid) || string.IsNullOrWhiteSpace(path)) throw new InvalidDataException();
                owned.Add(new(id, sid, path));
            }
            return new((string?)collection?.Attribute("EnforcementMode") == "Enabled", owned);
        }
        catch (Exception ex) when (ex is JsonException or XmlException or InvalidOperationException or KeyNotFoundException or InvalidDataException)
        {
            throw new PolicyFailure("Resposta da política local inválida.", true);
        }
    }

    public async Task ApplyAsync(IReadOnlyList<BlockRule> desired, CancellationToken token)
    {
        // The existing script preserves external rules and performs its own safety checks.
        // The Worker does not enable this operation in this increment.
        await PolicyCommand.RunAsync(Script, JsonSerializer.Serialize(new { action = "sync", rules = desired }), token);
    }
}
