using System.Text;

namespace PowerForge;

public sealed partial class DotNetPublishPipelineRunner
{
    private void HandlePolicy(DotNetPublishPolicyMode policy, string message)
    {
        switch (policy)
        {
            case DotNetPublishPolicyMode.Fail:
                throw new InvalidOperationException(message);
            case DotNetPublishPolicyMode.Skip:
                if (_logger.IsVerbose) _logger.Verbose($"{message} (policy=Skip)");
                break;
            case DotNetPublishPolicyMode.Warn:
            default:
                _logger.Warn(message);
                break;
        }
    }

    internal static string ApplyTemplate(string template, IReadOnlyDictionary<string, string> tokens)
    {
        var t = template ?? string.Empty;
        foreach (var kv in tokens)
            t = ReplaceOrdinalIgnoreCase(t, "{" + kv.Key + "}", kv.Value ?? string.Empty);
        return t;
    }

    internal static string ReplaceOrdinalIgnoreCase(string input, string oldValue, string newValue)
    {
        if (string.IsNullOrEmpty(input)) return input ?? string.Empty;
        if (string.IsNullOrEmpty(oldValue)) return input;

        var startIndex = 0;
        var idx = input.IndexOf(oldValue, startIndex, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return input;

        var sb = new StringBuilder(input.Length);
        while (idx >= 0)
        {
            sb.Append(input, startIndex, idx - startIndex);
            sb.Append(newValue ?? string.Empty);
            startIndex = idx + oldValue.Length;
            idx = input.IndexOf(oldValue, startIndex, StringComparison.OrdinalIgnoreCase);
        }

        sb.Append(input, startIndex, input.Length - startIndex);
        return sb.ToString();
    }
}
