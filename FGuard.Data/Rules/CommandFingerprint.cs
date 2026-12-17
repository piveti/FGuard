using System.Security.Cryptography;
using System.Text;
using FGuard.Core.Contracts;

namespace FGuard.Data.Rules;

internal static class CommandFingerprint
{
    public static string Compute(RuleRequest request)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
        writer.Write(request.ProtocolVersion);
        void Id(Guid id) => writer.Write(id.ToByteArray());
        void Draft(RuleDraft d)
        {
            writer.Write(d.AppName);
            writer.Write(d.ExecutablePath);
            writer.Write(d.StartTime.Ticks);
            writer.Write(d.EndTime.Ticks);
            writer.Write(d.Days.Length);
            foreach (var day in d.Days.OrderBy(x => (int)x)) writer.Write((int)day);
            writer.Write(d.Message);
            writer.Write(d.Enabled);
        }
        switch (request)
        {
            case CreateRuleRequest c:
                writer.Write("create"); Id(c.RuleId); Draft(c.Draft); break;
            case EditRuleRequest e:
                writer.Write("edit"); Id(e.RuleId); writer.Write(e.ExpectedRevision); Draft(e.Draft); break;
            case DeleteRuleRequest d:
                writer.Write("delete"); Id(d.RuleId); writer.Write(d.ExpectedRevision); break;
            case SetRuleEnabledRequest e:
                writer.Write("enabled"); Id(e.RuleId); writer.Write(e.ExpectedRevision); writer.Write(e.Enabled); break;
            default: throw new ArgumentException("Comando sem conteúdo mutável.");
        }
        writer.Flush();
        return Convert.ToHexString(SHA256.HashData(stream.ToArray()));
    }
}
