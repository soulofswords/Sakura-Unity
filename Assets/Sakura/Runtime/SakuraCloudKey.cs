using System;

namespace Sakura.Unity
{
    public static class SakuraCloudKey
    {
        public static string DetectProvider(string key)
        {
            key = (key ?? "").Trim();
            if (key.StartsWith("AIza", StringComparison.Ordinal) || key.StartsWith("AQ.", StringComparison.Ordinal)) return "gemini";
            if (key.StartsWith("sk-ant-", StringComparison.Ordinal)) return "anthropic";
            if (key.StartsWith("sk-or-", StringComparison.Ordinal)) return "openrouter";
            if (key.StartsWith("sk-proj-", StringComparison.Ordinal) || key.StartsWith("sk-svcacct-", StringComparison.Ordinal)) return "openai";
            if (key.StartsWith("gsk_", StringComparison.Ordinal)) return "groq";
            if (key.StartsWith("xai-", StringComparison.Ordinal)) return "xai";
            return null;
        }
    }
}
