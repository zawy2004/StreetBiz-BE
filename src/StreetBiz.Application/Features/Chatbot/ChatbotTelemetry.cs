using System.Diagnostics.Metrics;

namespace StreetBiz.Application.Features.Chatbot;

/// <summary>No question, user ID, credentials, raw exceptions, or record content in metric labels.</summary>
public static class ChatbotTelemetry
{
    public static readonly Meter Meter = new("StreetBiz.Chatbot", "1.0");
    public static readonly Histogram<double> TurnSeconds = Meter.CreateHistogram<double>("chatbot.turn.seconds", "s");
    public static readonly Histogram<double> FirstDeltaSeconds = Meter.CreateHistogram<double>("chatbot.first_delta.seconds", "s");
    public static readonly Counter<long> Tokens = Meter.CreateCounter<long>("chatbot.reserved_tokens");
    public static readonly Counter<long> Fallbacks = Meter.CreateCounter<long>("chatbot.fallbacks");
    public static readonly Counter<long> Turns = Meter.CreateCounter<long>("chatbot.turns");
    public static readonly Counter<long> ProviderErrors = Meter.CreateCounter<long>("chatbot.provider.errors");
    public static readonly Counter<long> OutOfScope = Meter.CreateCounter<long>("chatbot.out_of_scope");
    /// <summary>Tags: family (food / tool name / guide / small_talk / out_of_scope), path (deterministic / model).</summary>
    public static readonly Counter<long> Needs = Meter.CreateCounter<long>("chatbot.need");
    /// <summary>Tag source: ai / template / rejected / timeout / error.</summary>
    public static readonly Counter<long> LeadSource = Meter.CreateCounter<long>("chatbot.lead");

    /// <summary>How a specific question was answered: "ai" (analysis passed the answer guard), "rejected:&lt;rule&gt;", "error", "timeout".</summary>
    public static readonly Counter<long> Analysis = Meter.CreateCounter<long>("chatbot.analysis");
    public static readonly Histogram<double> VoiceReplySeconds = Meter.CreateHistogram<double>("chatbot.voice.reply.seconds", "s");
    public static readonly Histogram<double> VoiceSessionSeconds = Meter.CreateHistogram<double>("chatbot.voice.session.seconds", "s");
    public static readonly Counter<long> VoiceTokens = Meter.CreateCounter<long>("chatbot.voice.tokens");
    public static readonly Counter<long> VoiceReconnects = Meter.CreateCounter<long>("chatbot.voice.reconnects");
}
