using System.Text;
using System.Text.Json;
using StreetBiz.Application.Common.Exceptions;

namespace StreetBiz.Application.Features.Chatbot;

public sealed class ChatbotService(IChatbotActorResolver actors, IChatbotStore store, ChatbotTools tools,
    ChatbotKnowledge knowledge, IEnumerable<IChatbotModel> providers, IChatbotEvents events,
    ChatbotRuntime runtime, ChatbotSettings settings, TimeProvider clock, IChatbotAttachments attachments,
    IChatbotPublicImages? publicImages = null, IChatbotLearning? learning = null, ChatbotRetriever? retriever = null)
{
    private DateTimeOffset Now => clock.GetUtcNow().ToOffset(TimeSpan.FromHours(7));

    public void RequireEnabled()
    {
        if (!settings.Enabled) throw new ChatbotException(503, "disabled", "Trợ lý đang tạm nghỉ. Bạn vẫn có thể dùng các chức năng trên web.");
    }

    public async Task<ChatbotSendResult> SendAsync(string conversationId, ChatbotSendRequest original, CancellationToken requestAborted)
    {
        RequireEnabled();
        ChatbotPrivacy.Validate(original, settings);
        var actor = await actors.RequireAsync(requestAborted);
        var request = original with { Content = ChatbotPrivacy.Text(original.Content.Trim(), settings.MaxQuestionCharacters), ClientRequestId = Guid.Parse(original.ClientRequestId).ToString("D") };
        var contextTool = ChatbotNavigation.ContextTool(actor.Role, request.PageContext);
        if (request.AttachmentIds is { Length: > 0 } && !settings.AttachmentsEnabled)
            throw new ChatbotException(400, "attachments_disabled", "Ảnh chưa được bật. Vui lòng mô tả bằng văn bản; không gửi giấy tờ định danh.");
        using var admission = runtime.Enter(actor.UserId);
        // Position is per-request input, not part of the replay identity: a retry from a few metres away is the same turn.
        var started = await store.StartAsync(actor, conversationId, request with { Location = null }, requestAborted);
        if (started.IsReplay) return started.Messages;
        var message = started.Messages.AssistantMessage with { HasAttachments = request.AttachmentIds is { Length: > 0 }, ResponseStyle = request.ResponseStyle };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        deadline.CancelAfter(TimeSpan.FromSeconds(settings.TurnTimeoutSeconds));
        using var registered = runtime.Register(message.Id, deadline);
        var ct = deadline.Token;
        var sequence = 0L;
        var startedAt = clock.GetUtcNow();
        var body = new StringBuilder();
        var pending = new StringBuilder();
        var lastFlush = clock.GetUtcNow();
        var lastSave = clock.GetUtcNow();
        var lastAccess = DateTimeOffset.MinValue;
        var usage = new ChatbotUsage(0, 0);
        var reservedInput = 0;
        var reservedOutput = 0;
        var evidence = new List<ChatbotEvidence>();
        var exchanges = new List<ChatbotToolExchange>();
        IReadOnlyList<ChatbotImage> images = [];
        string? providerName = null, modelId = null;
        // Learning from earlier answers (ChatbotLearning): what memory suggests, and what this turn did.
        IReadOnlyList<ChatbotLearnedRoute> memory = [];
        var recall = ChatbotRecall.None;
        var experience = "";
        string? answeredGuide = null;
        var recalled = false;
        var learnable = true;
        // Retrieved reviewed passages (RAG) and the rule that comes with them; empty when there are none.
        var ragRule = "";
        var need = ChatbotNeed.None;
        string? smallTalk = null;
        int? ordinal = null;
        ChatbotCard? ordinalCard = null;
        string? permitNote = null;
        var acted = false;

        async Task EnsureAccess(CancellationToken token, bool force = false)
        {
            if (!force && clock.GetUtcNow() - lastAccess < TimeSpan.FromMilliseconds(500)) return;
            if (!await actors.IsActiveAsync(actor, token)) throw new ChatbotException(401, "session_expired", "Phiên đăng nhập không còn hiệu lực.");
            if (!await store.IsGeneratingAsync(conversationId, message.Id, token)) throw new OperationCanceledException(token);
            lastAccess = clock.GetUtcNow();
        }
        async Task Emit(string type, object payload, CancellationToken token)
        {
            await events.PublishAsync(actor, new(Guid.NewGuid().ToString("N"), conversationId, message.Id, request.ClientRequestId,
                1, ++sequence, message.Version, Now, type, payload), token);
        }
        async Task Flush(CancellationToken token, bool force = false)
        {
            if (pending.Length == 0 || (!force && clock.GetUtcNow() - lastFlush < TimeSpan.FromMilliseconds(80))) return;
            await EnsureAccess(token);
            var delta = pending.ToString(); pending.Clear();
            message = message with { Content = body.ToString(), Version = message.Version + 1 };
            await Emit("delta", new { delta }, token);
            lastFlush = clock.GetUtcNow();
            if (lastFlush - lastSave > TimeSpan.FromSeconds(1))
            {
                await store.SaveAsync(actor, message, providerName, modelId, usage, token);
                lastSave = lastFlush;
            }
        }
        async Task Delta(string text, CancellationToken token)
        {
            await EnsureAccess(token);
            if (body.Length == 0 && text.Length > 0) ChatbotTelemetry.FirstDeltaSeconds.Record((clock.GetUtcNow() - startedAt).TotalSeconds, new KeyValuePair<string, object?>("role", actor.Role));
            body.Append(text); pending.Append(text);
            await Flush(token);
        }
        ChatbotFollowUp.Thread? thread = null;
        async Task<ChatbotEvidence> Execute(string tool, string args, bool publish = true, string? asked = null)
        {
            // A slot search the model starts mid-conversation keeps the ward and conditions already given.
            if (tool == "vendor.available_slots" && thread is { Tool: "vendor.available_slots" } slotThread && !args.Contains("\"earlier\"", StringComparison.Ordinal))
                args = ChatbotJson.Serialize(new { earlier = slotThread.Question });
            await EnsureAccess(ct);
            await Emit("status", new { code = "RETRIEVING", label = "Đang tra cứu dữ liệu được phép xem…" }, ct);
            try
            {
                // A follow-up passes the conversation's words, so filters read from them ("đang chờ xử lý") still hold.
                var result = await tools.ExecuteAsync(actor, tool, args, asked ?? request.Content, ct, request.Location);
                evidence.Add(result);
                await store.AuditToolAsync(actor, message.Id, tool, "SUCCESS", ct);
                // Cards first, while the lead is still being written: everything shown so far, so a client
                // can simply replace. Old clients ignore the event and get the same cards in `completed`.
                if (publish && result.Source.Kind == "LIVE_DATA" && result.Cards.Count > 0)
                    await Emit("cards", new
                    {
                        cards = evidence.Where(e => e.Source.Kind == "LIVE_DATA").SelectMany(e => e.Cards).Take(30).ToArray(),
                        actions = evidence.Where(e => e.Source.Kind == "LIVE_DATA").SelectMany(e => e.Actions).DistinctBy(a => a.Id).Take(30).ToArray(),
                        layout = ChatbotLayouts.For(evidence),
                    }, ct);
                return result;
            }
            catch (Exception ex) when (ex is AppException or ChatbotException)
            {
                await store.AuditToolAsync(actor, message.Id, tool, "DENIED_OR_UNAVAILABLE", ct);
                // Do not send exception internals or existence/ownership details to the model.
                throw new ChatbotException(404, "resource_unavailable", "Không lấy được dữ liệu này trong phạm vi tài khoản của bạn. Hãy chọn lại hồ sơ hoặc mở màn hình nghiệp vụ.");
            }
        }

        try
        {
            await Emit("started", started.Messages, ct);
            var earlier = await store.HistoryAsync(actor, conversationId, message.Ordinal - 1, ct);
            var answeredBefore = earlier.Items.Any(m => m.Status == "COMPLETED" && m.Sender == "ASSISTANT");
            // The lookup this conversation is on, when this turn continues it ("còn ô nào rẻ hơn không").
            thread = request.AttachmentIds is { Length: > 0 } ? null : ChatbotFollowUp.Last(actor.Role, earlier.Items);
            var follow = ChatbotFollowUp.For(actor.Role, request.Content, thread);
            // "Còn hồ sơ kinh doanh thì sao" after "đơn thuê nào đang chờ xử lý": the same question about
            // another lookup, so the earlier words (the "đang chờ" filter) go with it.
            var carried = thread is not null && ChatbotFollowUp.Leans(request.Content) ? thread.Question : null;
            if (request.AttachmentIds is not { Length: > 0 })
                need = ChatbotNeeds.Parse(request.Content, Now, Turns(earlier.Items));
            if (ChatbotIntent.WeatherTalk(need, request.Content, actor.Role) is { } weather)
            {
                // "Trời lạnh quá": a warm word and an offer to find food, no lookup and no weather claim.
                smallTalk = weather;
                await Delta(ChatbotReplies.WeatherSmallTalk(weather, actor.Role, need.Language), ct);
                return await Finish();
            }
            if (!need.IsFood && request.AttachmentIds is not { Length: > 0 } && ChatbotIntent.Social(request.Content) is { } social)
            {
                // "Cảm ơn nhé", "bạn làm được gì": one line for the role and its openers, no lookup and no model.
                smallTalk = social;
                await Delta(ChatbotReplies.Social(social, actor.Role, need.Language), ct);
                return await Finish();
            }
            if (!need.IsFood && !ChatbotScope.InScope(request.Content, answeredBefore, request.AttachmentIds is { Length: > 0 }, contextTool is not null, actor.Role))
            {
                // Not about StreetBiz: a fixed reply, with no model call and no data lookup.
                ChatbotTelemetry.OutOfScope.Add(1, new KeyValuePair<string, object?>("role", actor.Role));
                learnable = false;
                await Delta(ChatbotScope.Refusal(actor.Role), ct);
                return await Finish();
            }
            evidence.Add(knowledge.Evidence(actor.Role, request.Content));
            images = await attachments.ReadAsync(actor, request.AttachmentIds ?? [], ct);
            if (images.Count == 0 && request.Channel != "VOICE")
            {
                memory = await Memory(actor.Role, ct);
                recall = ChatbotLearning.Recall(actor.Role, request.Content, memory);
                experience = recall.Hint is null ? "" : "\n" + recall.Hint;
            }
            else learnable = false;
            if (images.Count > 0) evidence.Clear();
            // An image question must not be short-circuited by a text-only intent or page context.
            if (images.Count == 0)
            {
                if (ChatbotIntent.ActionRequest(actor.Role, request.Content) is { } act)
                {
                    acted = true;
                    await Delta(act.Notice + (act.Tool is null ? "" : "\n\n"), ct);
                    if (act.Tool is { } related) await Execute(related, "{}");
                    else return await Finish();
                }
                else if (need.Ordinal is { } position && actor.Role is "CUSTOMER" && LastDishes(earlier.Items) is { Count: > 0 } shown)
                {
                    // "Quán thứ hai": the dish at that place in the list just shown, looked up again live.
                    ordinal = position;
                    if (position <= shown.Count && shown[position - 1] is { Title.Length: >= 2 } chosen)
                    {
                        var found = await Execute("public.food", ChatbotJson.Serialize(new { query = chosen.Title.TrimEnd('…')[..Math.Min(100, chosen.Title.TrimEnd('…').Length)] }), publish: false);
                        ordinalCard = found.Cards.FirstOrDefault(c => c.Ref == chosen.Ref);
                        evidence[^1] = found with
                        {
                            Cards = ordinalCard is null ? [] : [ordinalCard],
                            Actions = found.Actions.Where(a => a.Id == ordinalCard?.ActionId).ToArray(),
                            Food = null,
                        };
                    }
                }
                else if (ChatbotIntent.StoreAsk(actor.Role, request.Content) is { } focus
                    && await Execute("public.store", StoreArguments(request.Content, focus), publish: false) is var named && FoundStore(named, evidence))
                    await Emit("cards", new { cards = named.Cards.Take(30).ToArray(), actions = named.Actions.Take(30).ToArray(), layout = ChatbotLayouts.For(evidence) }, ct);
                else if (ChatbotIntent.FoodTurn(actor.Role, need, request.Content) is { } food)
                {
                    await Emit("status", new { code = "RETRIEVING", label = FoodStatus(need) }, ct);
                    await Execute(food.Tool, food.Arguments);
                }
                else if (ChatbotIntent.SlotPermit(actor.Role, request.Content) is { } slotCode)
                    await Execute("ward.slot_permit", ChatbotJson.Serialize(new { slotCode }));
                else if (ChatbotIntent.WantsAvailableSlot(actor.Role, request.Content) || follow?.Tool == "vendor.available_slots")
                    // A follow-up keeps the ward and conditions already given; this turn's words win where they differ.
                    await Execute("vendor.available_slots", follow?.Tool == "vendor.available_slots"
                        ? ChatbotJson.Serialize(new { earlier = follow.Question }) : "{}");
                else if (ChatbotIntent.WantsOwnPermit(actor.Role, request.Content))
                {
                    // BR-39: each active contract's permit is checked live; the contract list only finds them.
                    var contracts = await Execute("vendor.contracts", "{}", publish: false);
                    var active = contracts.Cards.Where(c => c.Fields.Any(f => f.Label == "Trạng thái ghi nhận" && f.Value == "Đang hiệu lực"))
                        .Select(c => c.Fields.FirstOrDefault(f => f.Label == "Mã")?.Value).OfType<string>().Take(5).ToArray();
                    evidence.Remove(contracts);
                    var unissued = new List<string>();
                    foreach (var id in active)
                    {
                        // An active contract whose permit is not issued yet is a fact to state, not a failed turn.
                        try { await Execute("vendor.permit", ChatbotJson.Serialize(new { id })); }
                        catch (ChatbotException missing) when (missing.Status == 404) { unissued.Add(id); }
                    }
                    if (evidence.All(e => e.Tool != "vendor.permit")) evidence.Add(contracts);
                    if (unissued.Count > 0)
                        permitNote = $"Hợp đồng {string.Join(", ", unissued.Select(id => "#" + id))} đang hiệu lực nhưng **chưa có giấy phép điện tử để tra cứu**; mở hợp đồng để xem hoặc liên hệ cán bộ phường.";
                }
                // The open record wins ("hồ sơ này…"); a page-wide summary yields to a question that names another lookup.
                else if (contextTool is { } context
                    && !(ChatbotNavigation.IsPageWide(context.Tool) && ChatbotIntent.RoutedTool(actor.Role, request.Content) is { } asked && asked != context.Tool))
                    await Execute(context.Tool, context.Arguments);
                else if (ChatbotIntent.Parts(actor.Role, request.Content) is { Count: >= 2 } parts)
                {
                    // "Tôi còn nợ bao nhiêu và thuế năm nay bao nhiêu": each half's own lookup, so both are answered.
                    foreach (var (tool, part) in parts)
                        await Execute(tool, ChatbotIntent.Arguments(tool, part, DateOnly.FromDateTime(Now.DateTime)));
                }
                else if (ChatbotIntent.RoutedTool(actor.Role, request.Content) is { } intent)
                {
                    // A comparison of periods looks up each period; anything else, the one lookup.
                    foreach (var arguments in ChatbotIntent.ArgumentSets(intent, request.Content, DateOnly.FromDateTime(Now.DateTime)))
                        await Execute(intent, arguments,
                            asked: follow?.Tool == intent ? ChatbotFollowUp.Join(follow.Question, request.Content)
                                : carried is not null ? ChatbotFollowUp.Join(carried, request.Content) : null);
                }
                else if (follow is { } on)
                {
                    // "Còn tháng trước thì sao": the lookup the conversation is on, with this turn's details.
                    foreach (var arguments in ChatbotIntent.ArgumentSets(on.Tool, request.Content, DateOnly.FromDateTime(Now.DateTime)))
                        await Execute(on.Tool, arguments, asked: ChatbotFollowUp.Join(on.Question, request.Content));
                }
                else if (recall.Tool is { } learnedTool)
                {
                    // A lookup people found right for questions like this one, run with this caller's own scope.
                    try { await Execute(learnedTool, "{}"); recalled = true; }
                    catch (ChatbotException ex) when (ex.Code == "resource_unavailable") { /* not available to this account now: let the model choose */ }
                }
            }
            var history = earlier.Items
                .Where(m => m.Status == "COMPLETED")
                .TakeLast(8).Select(m => new ChatbotHistoryEntry(m.Sender.ToLowerInvariant(),
                    m.Sources.Any(s => s.Kind == "LIVE_DATA") && !m.Sources.Any(s => s.Id.StartsWith("live:public.food", StringComparison.Ordinal))
                        ? "Các đối tượng đã xem (phải tra cứu lại trạng thái): " + string.Join("; ", m.Cards.Take(5).Select(c => c.Title))
                        : ChatbotPrivacy.Text(m.Content, 1500))).ToArray();
            if (images.Count > 0) history = history.TakeLast(2).ToArray();
            var comparePhotos = images.Count > 0 && ChatbotFoodPhoto.NeedsComparison(request.Content);
            var complex = comparePhotos || request.Content.Length > 1200;
            var models = providers.Where(p => p.Available && (images.Count == 0 || p.Name == "GEMINI"))
                .OrderBy(p => p.Name == (images.Count > 0 ? "GEMINI" : "GROQ") ? 0 : 1).Take(settings.CrossProviderFallback ? 2 : 1).ToArray();
            // Legal grounds, fine amounts and a buyer's permit check are answered from the reviewed guide alone.
            var guideOnly = images.Count == 0 && !acted && evidence.All(e => e.Source.Kind != "LIVE_DATA") ? ChatbotIntent.GuideOnly(actor.Role, request.Content) : null;
            var legalOnly = guideOnly is not null;
            // A specific question (what if, compare, why, advice…) is reasoned over the live data by the model,
            // every figure checked by ChatbotAnswerGuard; a miss falls through to the reviewed answer below.
            var specific = images.Count == 0 && !acted && !legalOnly && ordinal is null && !need.IsFood && settings.AnalysisEnabled && models.Length > 0
                && !evidence.Any(e => e.Food is not null || e.Tool is "public.food" or "public.food_suggest" or "public.store" or "vendor.available_slots")
                ? ChatbotFollowUp.Kind(ChatbotIntent.Specific(actor.Role, request.Content), request.Content, thread)
                    // "Cái nào quá hạn lâu nhất" after a lookup: one detail of what was shown, read from the data.
                    ?? (follow is not null && ChatbotFollowUp.Pointed(request.Content) ? "followup" : null)
                : null;
            var analysis = specific is { } kind ? await Analyze(kind, history, models) : null;
            if (legalOnly)
            {
                await Delta(ChatbotKnowledge.Guides.Single(g => g.Id == guideOnly).Text, ct);
            }
            else if (ordinal is { } k)
                await Delta(ChatbotReplies.Ordinal(k, ordinalCard, need.Language), ct);
            else if (analysis is not null)
            {
                if (permitNote is not null) analysis += "\n\n" + permitNote;
                await Delta(analysis + (evidence.Any(e => e.Source.Kind == "LIVE_DATA") ? "\n\nDữ liệu phản ánh thời điểm tra cứu." : ""), ct);
            }
            else if (FoodLead(evidence, need, conversationId, request.ResponseStyle, await AiLead()) is { } lead)
                await Delta(lead, ct);
            else if (evidence.FindIndex(e => e.Tool == "navigation.list") is var at and >= 0 && evidence.All(e => e.Source.Kind != "LIVE_DATA"))
            {
                // "Mở màn hình…": the one screen asked for as the button, or the role's screens when none fits.
                var screens = evidence[at];
                if (ChatbotNavigation.Pick(screens.Actions, request.Content) is { } screen)
                {
                    evidence[at] = screens with { Actions = [screen] };
                    await Delta($"Bạn mở **{screen.Label}** bằng nút bên dưới.", ct);
                }
                else
                    await Delta("Đây là các màn hình bạn mở được: " + string.Join(", ", screens.Actions.Select(a => $"**{a.Label}**")) + ". Chọn nút tương ứng bên dưới.", ct);
            }
            else if (evidence.Any(e => e.Source.Kind == "LIVE_DATA"))
            {
                var factual = FactualAnswer(evidence, request.ResponseStyle, request.Content);
                // The note about contracts with no permit sits with the answer, above the "as of lookup" footer.
                var footer = factual.LastIndexOf("\n\nDữ liệu phản ánh", StringComparison.Ordinal);
                if (permitNote is not null)
                    factual = footer < 0 ? factual + "\n\n" + permitNote : factual.Insert(footer, "\n\n" + permitNote);
                await Delta(factual, ct);
            }
            else if (images.Count == 0 && request.ResponseStyle != "detailed" && recall.Guide is { } learnedGuide)
            {
                // The guide people rated as the answer to questions like this one.
                answeredGuide = learnedGuide.Id; recalled = true;
                await Delta(GuideAnswer(learnedGuide, null, request.ResponseStyle), ct);
            }
            else if (images.Count == 0 && request.ResponseStyle != "detailed" && knowledge.Confident(actor.Role, request.Content) is { } sure)
            {
                if (recall.AvoidGuides.Contains(sure.Guide.Id))
                    // People said this guide missed the point: ask what they need, from reviewed guides only.
                    await Delta(ClarifyAnswer(knowledge.Search(actor.Role, request.Content, 3)), ct);
                else
                {
                    answeredGuide = sure.Guide.Id;
                    await Delta(GuideAnswer(sure.Guide, sure.Next, request.ResponseStyle), ct);
                }
            }
            else if (models.Length == 0)
            {
                if (images.Count > 0) throw new ChatbotException(503, "image_unavailable", "Chưa có dịch vụ xử lý ảnh. Hãy mô tả vấn đề bằng văn bản.");
                answeredGuide = knowledge.Search(actor.Role, request.Content, 1)[0].Id;
                await Delta(BasicAnswer(actor, request.Content, evidence, request.ResponseStyle), ct);
            }
            else
            {
                await AddPassages();
                var complete = false;
                var calls = evidence.Count(e => e.Source.Kind == "LIVE_DATA");
                var steps = 0;
                try
                {
                foreach (var model in models)
                {
                    providerName = model.Name;
                    exchanges.Clear();
                    try
                    {
                        var answered = false;
                        var availableTools = tools.Definitions(actor.Role, photo: images.Count > 0)
                            .Where(t => images.Count == 0 || t.Name == "public.food").ToArray();
                        if (images.Count > 0)
                            await Emit("status", new { code = "ANALYZING_IMAGE", label = "Đang nhận diện ảnh và nội dung câu hỏi…" }, ct);
                        while (availableTools.Length > 0 && steps < settings.MaxModelSteps - 1)
                        {
                            await EnsureAccess(ct);
                            var input = new ChatbotProviderRequest(ChatbotKnowledge.SystemPrompt(actor) + "\n" + ChatbotPresentation.Instruction(request.ResponseStyle) + experience + ragRule, history, request.Content,
                                availableTools, evidence, exchanges, false, complex, images);
                            input = Reserve(input);
                            var selection = await Generate(model, input, (_, _) => Task.CompletedTask);
                            steps++; modelId = selection.Model;
                            Charge(selection.Usage);
                            if (selection.ToolCalls.Count == 0)
                            {
                                if (!string.IsNullOrWhiteSpace(selection.Text)
                                    && evidence.All(e => e.Source.Kind != "LIVE_DATA" || e.Tool == "public.food"))
                                {
                                    await Delta(selection.Text, ct);
                                    answered = true;
                                }
                                break;
                            }
                            if (selection.ToolCalls.Count + calls > settings.MaxToolCalls)
                                throw new ChatbotException(422, "tool_budget", "Câu hỏi cần quá nhiều lượt tra cứu. Hãy chia nhỏ theo từng hồ sơ.");
                            var replies = new List<ChatbotToolReply>();
                            foreach (var call in selection.ToolCalls)
                            {
                                if (!availableTools.Any(t => t.Name == call.Name))
                                    throw new ChatbotException(403, "tool_denied", "Chức năng này không được phép trong lượt hỏi hiện tại.");
                                calls++;
                                var result = await Execute(call.Name, call.Arguments);
                                replies.Add(new(call.Id, call.Name, result.Json));
                                if (images.Count > 0 && call.Name == "public.food" && !comparePhotos)
                                {
                                    var query = ChatbotJson.Read<JsonElement>(call.Arguments).GetProperty("query").GetString()!.Trim();
                                    var hint = ChatbotFoodPhoto.Hint(call.Arguments);
                                    string? broader = null;
                                    if (result.Cards.Count == 0 && calls < settings.MaxToolCalls
                                        && ChatbotFoodPhoto.BroaderQuery(query) is { } broad)
                                    {
                                        calls++;
                                        result = await Execute("public.food", ChatbotJson.Serialize(new { query = broad }));
                                        broader = broad;
                                    }
                                    var found = result.Cards.Count > 0;
                                    foreach (var alternative in hint.Alternatives)
                                    {
                                        if (calls >= settings.MaxToolCalls) break;
                                        calls++;
                                        found |= (await Execute("public.food", ChatbotJson.Serialize(new { query = alternative }))).Cards.Count > 0;
                                    }
                                    evidence.Add(ChatbotFoodPhoto.Candidates(hint, Now));
                                    await Delta(ChatbotFoodPhoto.Answer(query, found, broader, hint.Alternatives) + "\n\n", ct);
                                    answered = true;
                                }
                                if (comparePhotos && publicImages is not null && result.PublicImages is { Count: > 0 })
                                {
                                    await Emit("status", new { code = "COMPARING_IMAGES", label = "Đang đối chiếu ảnh món/quầy công khai…" }, ct);
                                    var references = await publicImages.ReadAsync(result.PublicImages.Take(Math.Max(0, 4 - images.Count)).ToArray(), ct);
                                    images = images.Concat(references).ToArray();
                                }
                            }
                            if (selection.NativeAssistant is { } native) exchanges.Add(new(model.Name, native, replies));
                            if (evidence.Any(e => e.Authoritative || e.Tool is "public.food" or "public.food_suggest")) break;
                        }
                        if (answered) { }
                        else if (images.Count == 0 && FoodLead(evidence, need, conversationId, request.ResponseStyle, await AiLead()) is { } chosenLead)
                            await Delta(chosenLead, ct);
                        else if (evidence.Any(e => e.Source.Kind == "LIVE_DATA" && e.Tool != "public.food"))
                        {
                            // Live amounts/status/permit claims are formatted from verified data, never guessed by an LLM.
                            await Delta(FactualAnswer(evidence, request.ResponseStyle, request.Content), ct);
                        }
                        else
                        {
                            if (steps >= settings.MaxModelSteps) throw new ChatbotException(422, "model_budget", "Hãy chia câu hỏi thành các phần ngắn hơn.");
                            await Emit("status", new { code = "GENERATING", label = "Đang soạn câu trả lời…" }, ct);
                            var input = new ChatbotProviderRequest(ChatbotKnowledge.SystemPrompt(actor) + "\n" + ChatbotPresentation.Instruction(request.ResponseStyle) + experience + ragRule, history, request.Content,
                                [], evidence, exchanges, true, complex, images);
                            input = Reserve(input);
                            var result = await Generate(model, input, Delta);
                            steps++; modelId = result.Model; Charge(result.Usage);
                        }
                        if (images.Count > 0)
                            evidence.Add(new("image.analysis", "{}", new("image-analysis", "Nhận định AI từ ảnh bạn gửi — chưa được xác minh", "IMAGE_ANALYSIS", Now, null, null), [], [], false));
                        complete = true; break;
                    }
                    catch (ChatbotProviderException ex) when (ex.Transient && body.Length == 0 && model != models.Last())
                    {
                        ChatbotTelemetry.Fallbacks.Add(1, new KeyValuePair<string, object?>("provider", model.Name));
                        await Emit("status", new { code = "RETRYING", label = "Dịch vụ đang bận, đang thử kết nối dự phòng…" }, ct);
                    }
                }
                if (!complete) throw new ChatbotException(503, "provider_unavailable", "Trợ lý chưa thể trả lời lúc này. Bạn có thể thử lại hoặc mở chức năng bên dưới.");
                }
                catch (Exception ex) when (images.Count == 0 && body.Length == 0 && !ct.IsCancellationRequested
                    && (ex is ChatbotProviderException || ex is ChatbotException { Code: "provider_unavailable" or "turn_budget" }))
                {
                    // Every provider failed before writing a word: the reviewed no-model answer (live data as the
                    // server formats it, or the best-matching guide) rather than an error.
                    ChatbotTelemetry.Fallbacks.Add(1, new KeyValuePair<string, object?>("provider", "basic"));
                    await Delta(BasicAnswer(actor, request.Content, evidence, request.ResponseStyle), ct);
                }
            }
            return await Finish();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var cancelled = ex is OperationCanceledException;
            var error = ex is ChatbotException known
                ? new ChatbotError(known.Code, known.Message, known.Status is not (401 or 403))
                : ex is ChatbotProviderException provider ? ProviderError(provider)
                : new ChatbotError(cancelled ? "interrupted" : "provider_unavailable",
                    cancelled ? "Câu trả lời đã dừng hoặc quá thời gian. Bạn có thể thử lại." : "Không thể hoàn tất câu trả lời lúc này. Vui lòng thử lại.", true);
            message = message with { Content = ChatbotPrivacy.Text(body.ToString(), settings.MaxOutputTokens * 16), Status = cancelled ? "INTERRUPTED" : "FAILED",
                CompletedAt = Now, Version = message.Version + 1, Error = error,
                Cards = evidence.Where(IsFood).SelectMany(e => e.Cards).Take(30).ToArray(),
                Actions = evidence.Where(IsFood).SelectMany(e => e.Actions).DistinctBy(a => a.Id).Take(30).ToArray(),
                Sources = evidence.Where(IsFood).Select(e => e.Source).DistinctBy(s => s.Id).ToArray(),
                Layout = ChatbotLayouts.For(evidence.Where(IsFood).ToArray()) };
            await store.SaveAsync(actor, message, providerName, modelId, usage, cleanup.Token);
            // Do not publish/return content after the caller's account/session lost access.
            if (!await actors.IsActiveAsync(actor, cleanup.Token)) throw new ChatbotException(401, "session_expired", "Phiên đăng nhập không còn hiệu lực.");
            var saved = await store.MessageAsync(actor, conversationId, message.Id, cleanup.Token);
            await Emit(saved.Status == "CANCELLED" ? "cancelled" : "failed", saved, cleanup.Token);
            return new(started.Messages.UserMessage, saved);
        }

        finally
        {
            foreach (var image in images) System.Security.Cryptography.CryptographicOperations.ZeroMemory(image.Bytes);
            var tags = new System.Diagnostics.TagList { { "role", actor.Role }, { "provider", providerName ?? "KB" }, { "status", message.Status } };
            ChatbotTelemetry.TurnSeconds.Record((clock.GetUtcNow() - startedAt).TotalSeconds, tags);
            ChatbotTelemetry.Turns.Add(1, tags);
            ChatbotTelemetry.Tokens.Add(usage.InputTokens + usage.OutputTokens, tags);
            ChatbotTelemetry.Needs.Add(1, new KeyValuePair<string, object?>("family", smallTalk is not null ? "small_talk"
                    : need.IsFood ? "food" : evidence.FirstOrDefault(e => e.Source.Kind == "LIVE_DATA")?.Tool ?? (evidence.Count == 0 ? "out_of_scope" : "guide")),
                new KeyValuePair<string, object?>("path", modelId is null ? "deterministic" : "model"));
        }

        // Completes the turn from whatever has been written so far: a model answer, a data card or a refusal.
        async Task<ChatbotSendResult> Finish()
        {
            await Flush(ct, true);
            await EnsureAccess(ct, true);
            message = message with { Content = evidence.Any(e => e.Source.Kind == "LIVE_DATA" && e.Tool != "public.food") ? body.ToString() : ChatbotPrivacy.Text(body.ToString(), settings.MaxOutputTokens * 16), Status = "COMPLETED",
                CompletedAt = Now, Version = message.Version + 1, Checklist = ChatbotPresentation.Checklist(evidence),
                Sources = evidence.Select(e => e.Source).DistinctBy(s => s.Id).ToArray(),
                Cards = evidence.SelectMany(e => e.Cards).Take(30).ToArray(),
                Actions = evidence.SelectMany(e => e.Actions).Concat(ChatbotNavigation.ForRole(actor.Role)).DistinctBy(a => a.Id).Take(30).ToArray(),
                Layout = ChatbotLayouts.For(evidence),
                Understood = evidence.Any(e => e.Tool == "public.food_suggest" && e.Food is not null) && need.IsFood ? ChatbotNeeds.Chips(need, request.Location is not null) : null,
                Suggestions = smallTalk is { } talk ? ChatbotReplies.WeatherSuggestions(talk, actor.Role, need.Language)
                    : evidence.LastOrDefault(e => e.Food is not null) is { Food: { } outcome } shownFood ? ChatbotSuggestions.ForFood(need, outcome, shownFood.Cards)
                    : ChatbotSuggestions.For(actor.Role, request.Content, evidence,
                        evidence.Any(e => e.Tool == "help.search") ? knowledge.Search(actor.Role, request.Content, 1)[0].Id : null, memory),
                Learning = Tag() };
            await store.SaveAsync(actor, message, providerName, modelId, usage, ct);
            // A route memory chose is not fresh evidence for itself; only ratings move it further.
            if (message.Learning is { Recalled: false } tag) await Learn(actor.Role, tag, 1, 0, 0, ct);
            var saved = await store.MessageAsync(actor, conversationId, message.Id, ct);
            await Emit(saved.Status == "COMPLETED" ? "completed" : "cancelled", saved, ct);
            return new(started.Messages.UserMessage, saved);
        }

        // Only for a turn the model will answer: the deterministic answers above need no retrieval.
        async Task AddPassages()
        {
            if (retriever is null || images.Count > 0) return;
            try
            {
                var shown = knowledge.Search(actor.Role, request.Content).Select(g => "guide:" + g.Id).ToHashSet();
                var hits = (await retriever.SearchAsync(actor.Role, request.Content, ct: ct))
                    .Where(h => !shown.Contains(h.Passage.Id)).ToArray();
                if (hits.Length == 0) return;
                evidence.Add(ChatbotRetriever.Evidence(hits));
                ragRule = "\n" + ChatbotRetriever.PromptRule;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { /* retrieval only helps; answer without it */ }
        }

        ChatbotLearningTag? Tag()
        {
            if (!learnable || ChatbotLearning.RouteOf(actor.Role, evidence, answeredGuide) is not { } route
                || ChatbotLearning.Key(request.Content) is not { } key) return null;
            return new(key, route, recalled);
        }

        // §5.3: a warmer first sentence for food suggestions, written by the text model from the top
        // three dishes only and kept only if ChatbotLeadGuard finds nothing it cannot ground. Any miss
        // (off, no model, slow, rejected) is the reviewed template; the cards never wait for it.
        async Task<string?> AiLead()
        {
            if (images.Count > 0 || evidence.LastOrDefault(e => e.Food is not null) is not { Tool: "public.food_suggest", Food.Count: > 0 } shown) return null;
            // "Rẻ nhất" is answered from the prices themselves (CheapestLead); no model sentence needed.
            if (shown.Food!.Request.Cheapest) return null;
            var writer = settings.AiLeadEnabled ? providers.Where(p => p.Available).OrderBy(p => p.Name == "GROQ" ? 0 : 1).FirstOrDefault() : null;
            if (writer is null)
            {
                ChatbotTelemetry.LeadSource.Add(1, new KeyValuePair<string, object?>("source", "template"));
                return null;
            }
            var facts = ChatbotLeadGuard.Facts(shown.Cards, need);
            var source = new ChatbotSource("lead:facts", "Món đã chọn cho câu dẫn", "LEAD_FACTS", Now, null, null);
            using var leadDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            leadDeadline.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(100, settings.AiLeadTimeoutMilliseconds)));
            string outcome;
            try
            {
                var input = Reserve(new ChatbotProviderRequest(ChatbotLeadGuard.Prompt(actor.Role, need.Language), [], request.Content, [],
                    [new("lead.facts", facts.Json, source, [], [], false)], [], false));
                var result = await writer.GenerateAsync(input, (_, _) => Task.CompletedTask, leadDeadline.Token);
                Charge(result.Usage);
                providerName ??= writer.Name; modelId ??= result.Model;
                var checkedLead = result.ToolCalls.Count == 0 ? ChatbotLeadGuard.Check(result.Text, facts) : null;
                outcome = checkedLead is null ? "rejected" : "ai";
                ChatbotTelemetry.LeadSource.Add(1, new KeyValuePair<string, object?>("source", outcome));
                return checkedLead;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { outcome = "timeout"; }
            catch (Exception ex) when (ex is ChatbotProviderException or ChatbotException or HttpRequestException or IOException or JsonException) { outcome = "error"; }
            ChatbotTelemetry.LeadSource.Add(1, new KeyValuePair<string, object?>("source", outcome));
            return null;
        }

        // A specific question answered by reasoning over this turn's live data. The model may look up more
        // (another period to compare, the tax figures behind a group); the answer is buffered, never streamed,
        // and shown only if ChatbotAnswerGuard grounds every figure in it. One rewrite is allowed when the
        // guard finds a figure it cannot ground; anything else (no answer, an action claim, a provider error)
        // returns null and the reviewed template answers.
        async Task<string?> Analyze(string kind, IReadOnlyList<ChatbotHistoryEntry> history, IChatbotModel[] models)
        {
            await Emit("status", new { code = "ANALYZING", label = "Đang phân tích số liệu để trả lời đúng câu hỏi…" }, ct);
            var today = DateOnly.FromDateTime(Now.DateTime);
            var prompt = ChatbotAnalysis.System(actor, kind, today, request.ResponseStyle ?? "");
            // With the data already looked up, only those lookups and the ones that hold related figures may run
            // (another period, the fees behind a total); with none, any of the role's. Keeps the request small.
            var used = evidence.Where(e => e.Source.Kind == "LIVE_DATA").Select(e => e.Tool).ToHashSet();
            var allowed = used.Concat(used.SelectMany(ChatbotAnalysis.Related)).ToHashSet();
            var available = tools.Definitions(actor.Role, photo: false)
                .Where(t => used.Count == 0 || allowed.Contains(t.Name)).ToArray();
            // Lookups the model runs are kept only with its answer; the reviewed template answers the question as routed.
            var routed = evidence.Count;
            // The whole analysis has its own deadline; past it the reviewed answer is shown at once.
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, settings.AnalysisTimeoutSeconds)));
            var maxSteps = Math.Max(1, settings.AnalysisMaxSteps);
            var outcome = "error";
            foreach (var model in models)
            {
                providerName = model.Name;
                exchanges.Clear();
                try
                {
                    string? text = null;
                    var calls = evidence.Count(e => e.Source.Kind == "LIVE_DATA");
                    var steps = 0;
                    while (text is null && steps < maxSteps)
                    {
                        await EnsureAccess(ct);
                        var last = steps == maxSteps - 1;
                        var (result, written) = await Write(model, new(prompt, history, request.Content, last ? [] : available, ChatbotAnalysis.Brief(evidence), exchanges, last, true, MaxOutputTokens: ChatbotAnalysis.MaxOutputTokens), budget.Token);
                        steps++;
                        if (result.ToolCalls.Count == 0) { text = written; break; }
                        var replies = new List<ChatbotToolReply>();
                        foreach (var call in result.ToolCalls)
                        {
                            if (!available.Any(t => t.Name == call.Name) || calls >= settings.MaxToolCalls)
                            {
                                replies.Add(new(call.Id, call.Name, "{\"error\":\"not_available\"}"));
                                continue;
                            }
                            calls++;
                            try { replies.Add(new(call.Id, call.Name, ChatbotAnalysis.Compact(await Execute(call.Name, call.Arguments)))); }
                            catch (ChatbotException) { replies.Add(new(call.Id, call.Name, "{\"error\":\"unavailable\"}")); }
                        }
                        if (result.NativeAssistant is { } native) exchanges.Add(new(model.Name, native, replies));
                    }
                    var check = ChatbotAnswerGuard.Check(text, evidence, request.Content, today);
                    // One rewrite when a figure, date or code could not be grounded: name it and ask again, no tools.
                    if (!check.Passed && check.Outcome is "number" or "date" or "slot" or "time" or "too_long" or "consequence" or "name")
                    {
                        var note = check.Outcome switch
                        {
                            "too_long" => "Câu trả lời vừa rồi quá dài. Viết lại ngắn hơn (tối đa khoảng 150 từ).",
                            "name" => $"Câu trả lời vừa rồi viết sai tên \"{check.Detail}\". Viết lại, chép nguyên văn tên từ dữ liệu.",
                            "consequence" => $"Câu trả lời vừa rồi nêu hệ quả \"{check.Detail}\" nhưng dữ liệu và quy tắc tra cứu không nói điều đó xảy ra. Viết lại, chỉ nêu hệ quả có trong \"rules\" của dữ liệu.",
                            _ => $"Câu trả lời vừa rồi có \"{check.Detail}\" không có trong dữ liệu tra cứu và không tính được từ dữ liệu. Viết lại, chỉ dùng số liệu có trong dữ liệu; nếu không đủ dữ liệu thì nói rõ.",
                        };
                        var (_, rewritten) = await Write(model, new(prompt, history, request.Content + "\n\n(" + note + ")", [], ChatbotAnalysis.Brief(evidence), exchanges, true, true, MaxOutputTokens: ChatbotAnalysis.MaxOutputTokens), budget.Token);
                        check = ChatbotAnswerGuard.Check(rewritten, evidence, request.Content, today);
                        if (check.Passed) check = check with { Outcome = "ai_rewritten" };
                    }
                    outcome = check.Passed ? check.Outcome : "rejected:" + check.Outcome;
                    if (!check.Passed) evidence.RemoveRange(routed, evidence.Count - routed);
                    ChatbotTelemetry.Analysis.Add(1, new KeyValuePair<string, object?>("outcome", outcome),
                        new KeyValuePair<string, object?>("kind", kind), new KeyValuePair<string, object?>("role", actor.Role));
                    return check.Text;
                }
                catch (ChatbotProviderException) when (budget.IsCancellationRequested && !ct.IsCancellationRequested) { outcome = "timeout"; break; }
                catch (ChatbotProviderException ex) when (ex.Transient && model != models.Last() && !ct.IsCancellationRequested)
                {
                    ChatbotTelemetry.Fallbacks.Add(1, new KeyValuePair<string, object?>("provider", model.Name));
                }
                catch (ChatbotProviderException ex) { outcome = "error:" + ex.Category; break; }
                catch (ChatbotException ex) when (ex.Code is "turn_budget" or "context_budget") { outcome = "budget"; break; }
            }
            ChatbotTelemetry.Analysis.Add(1, new KeyValuePair<string, object?>("outcome", outcome),
                new KeyValuePair<string, object?>("kind", kind), new KeyValuePair<string, object?>("role", actor.Role));
            evidence.RemoveRange(routed, evidence.Count - routed);
            return null;
        }

        // One buffered model call: the result and its whole text, nothing sent to the user.
        async Task<(ChatbotProviderResult Result, string Text)> Write(IChatbotModel model, ChatbotProviderRequest input, CancellationToken limit)
        {
            var buffered = new StringBuilder();
            var result = await GenerateOnce(model, Reserve(input), (chunk, _) =>
            {
                buffered.Append(chunk);
                if (buffered.Length > settings.MaxOutputTokens * 16) throw new ChatbotProviderException("output_limit", false);
                return Task.CompletedTask;
            }, limit);
            modelId = result.Model;
            Charge(result.Usage);
            return (result, string.IsNullOrWhiteSpace(result.Text) ? buffered.ToString() : result.Text);
        }

        async Task<ChatbotProviderResult> Generate(IChatbotModel model, ChatbotProviderRequest input, Func<string, CancellationToken, Task> delta)
        {
            if (input.Images is not { Count: > 0 }) return await GenerateOnce(model, input, delta);
            for (var attempt = 0; ; attempt++)
            {
                var buffered = new StringBuilder();
                try
                {
                    var result = await GenerateOnce(model, input, (chunk, _) =>
                    {
                        buffered.Append(chunk);
                        if (buffered.Length > settings.MaxOutputTokens * 16)
                            throw new ChatbotProviderException("output_limit", false);
                        return Task.CompletedTask;
                    });
                    if (input.FinalAnswer)
                    {
                        var text = string.IsNullOrWhiteSpace(result.Text) ? buffered.ToString() : result.Text;
                        if (string.IsNullOrWhiteSpace(text)) throw new ChatbotProviderException("incomplete_response", true);
                        await delta(text, ct);
                    }
                    return result;
                }
                catch (ChatbotProviderException ex) when (attempt == 0 && !ct.IsCancellationRequested && ex.Transient
                    && ex.Category is "incomplete_response" or "network" or "provider_timeout" or "unexpected_tool_call" or "malformed_function_call")
                {
                    ChatbotTelemetry.Fallbacks.Add(1, new KeyValuePair<string, object?>("provider", model.Name));
                    await Emit("status", new { code = "RETRYING", label = "Phản hồi ảnh chưa hoàn tất, đang thử lại một lần…" }, ct);
                    input = Reserve(input);
                }
            }
        }

        async Task<ChatbotProviderResult> GenerateOnce(IChatbotModel model, ChatbotProviderRequest input, Func<string, CancellationToken, Task> delta, CancellationToken? limit = null)
        {
            using var callDeadline = CancellationTokenSource.CreateLinkedTokenSource(limit ?? ct);
            callDeadline.CancelAfter(TimeSpan.FromSeconds(input.Images is { Count: > 0 }
                ? Math.Min(settings.ProviderTimeoutSeconds, settings.ImageProviderTimeoutSeconds) : settings.ProviderTimeoutSeconds));
            try
            {
                var result = await model.GenerateAsync(input, delta, callDeadline.Token);
                if (result.Text.Length > settings.MaxOutputTokens * 16) throw new ChatbotProviderException("output_limit", true);
                return result;
            }
            catch (ChatbotProviderException error)
            {
                ChatbotTelemetry.ProviderErrors.Add(1, new KeyValuePair<string, object?>("provider", model.Name),
                    new KeyValuePair<string, object?>("category", error.Category));
                throw;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                ChatbotTelemetry.ProviderErrors.Add(1, new KeyValuePair<string, object?>("provider", model.Name),
                    new KeyValuePair<string, object?>("category", "provider_timeout"));
                throw new ChatbotProviderException("provider_timeout", true);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
            {
                ChatbotTelemetry.ProviderErrors.Add(1, new KeyValuePair<string, object?>("provider", model.Name),
                    new KeyValuePair<string, object?>("category", "incomplete_response"));
                throw new ChatbotProviderException("incomplete_response", true);
            }
        }

        ChatbotProviderRequest Reserve(ChatbotProviderRequest input)
        {
            int Size(ChatbotProviderRequest value) => Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(value with { Images = null },
                new JsonSerializerOptions(ChatbotJson.Options) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            var size = Size(input);
            // Drop oldest context first; keep current evidence, permissions and the most recent pair.
            while (input.History.Count > 2 && (size > settings.MaxContextCharacters * 3
                || usage.InputTokens + usage.OutputTokens + (size + 2) / 3 + (input.Images?.Count ?? 0) * 4096 + Math.Min(settings.MaxOutputTokens, input.MaxOutputTokens ?? settings.MaxOutputTokens) > settings.MaxTurnTokenBudget))
            {
                input = input with { History = input.History.Skip(Math.Min(2, input.History.Count - 2)).ToArray() };
                size = Size(input);
            }
            var inputReserve = (size + 2) / 3 + (input.Images?.Count ?? 0) * 4096;
            if (size > settings.MaxContextCharacters * 3)
                throw new ChatbotException(422, "context_budget", "Nội dung tra cứu đã dài. Hãy hỏi tiếp bằng một cuộc trò chuyện mới hoặc chọn một hồ sơ.");
            var outputReserve = Math.Min(settings.MaxOutputTokens, input.MaxOutputTokens ?? settings.MaxOutputTokens);
            if (usage.InputTokens + usage.OutputTokens + inputReserve + outputReserve > settings.MaxTurnTokenBudget)
                throw new ChatbotException(422, "turn_budget", "Lượt này cần quá nhiều bước xử lý hoặc dữ liệu. Hãy thử lại với một yêu cầu cụ thể hơn; đây không phải hạn mức tài khoản.");
            // Conservative reservation remains charged on aborted/provider-failed calls.
            usage = new(usage.InputTokens + inputReserve, usage.OutputTokens + outputReserve);
            reservedInput = inputReserve;
            reservedOutput = outputReserve;
            return input;
        }
        // Metering is deliberately conservative even when a provider omits usage or a stream aborts.
        void Charge(ChatbotUsage next)
        {
            if (next.InputTokens > 0 && next.OutputTokens >= 0)
                usage = new(usage.InputTokens - reservedInput + next.InputTokens,
                    usage.OutputTokens - reservedOutput + next.OutputTokens);
            reservedInput = reservedOutput = 0;
        }
    }

    /// <summary>
    /// Saves a 👍/👎 and teaches it to memory: the rating is credited to the route that produced the
    /// answer, for questions with the same words from the same role. Changing a rating moves it.
    /// </summary>
    public async Task FeedbackAsync(string id, string messageId, bool helpful, string? reason, CancellationToken ct)
    {
        var actor = await actors.RequireAsync(ct);
        var previous = await store.FeedbackAsync(actor, id, messageId, helpful, reason, ct);
        if (learning is null || previous == helpful) return;
        var message = await store.MessageAsync(actor, id, messageId, ct);
        if (message.Learning is not { } tag || !ChatbotLearning.Replayable(actor.Role, tag.Route)) return;
        await Learn(actor.Role, tag, 0, helpful ? 1 : previous == true ? -1 : 0, helpful ? (previous == false ? -1 : 0) : 1, ct);
    }

    private async Task<IReadOnlyList<ChatbotLearnedRoute>> Memory(string role, CancellationToken ct)
    {
        if (learning is null) return [];
        // Memory only helps: if it cannot be read (an older database), answer as before.
        try { return await learning.RecallAsync(role, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return []; }
    }

    private async Task Learn(string role, ChatbotLearningTag tag, int uses, int helpful, int unhelpful, CancellationToken ct)
    {
        if (learning is null) return;
        // A lesson that cannot be saved must never fail the answer it came from.
        try { await learning.RecordAsync(role, tag.Key, tag.Route, uses, helpful, unhelpful, ct); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    private static bool IsFood(ChatbotEvidence evidence) => evidence.Tool is "public.food" or "public.food_suggest";

    /// <summary>Earlier questions with the dishes their answers showed, oldest first, for follow-ups like "rẻ hơn".</summary>
    internal static IReadOnlyList<ChatbotNeeds.Turn> Turns(IReadOnlyList<ChatbotMessage> items)
    {
        var turns = new List<ChatbotNeeds.Turn>();
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].Sender != "USER") continue;
            var answer = i + 1 < items.Count && items[i + 1].Sender == "ASSISTANT" ? items[i + 1] : null;
            var dishes = answer?.Cards.Where(c => c.Kind == "dish").ToArray() ?? [];
            turns.Add(new(items[i].Content, dishes.Select(c => c.Ref).OfType<string>().ToArray(),
                dishes.Select(c => c.Price?.AmountVnd ?? 0).Where(p => p > 0).ToArray()));
        }
        return turns;
    }

    /// <summary>The dish cards of the latest answer, when that answer was a food list.</summary>
    private static IReadOnlyList<ChatbotCard> LastDishes(IReadOnlyList<ChatbotMessage> items) =>
        items.LastOrDefault(m => m.Sender == "ASSISTANT" && m.Status == "COMPLETED")?.Cards.Where(c => c.Kind == "dish" && c.Ref is not null).ToArray() ?? [];

    /// <summary>"Đang tìm món nóng gần bạn…": what is being looked up, in the person's own terms.</summary>
    private static string FoodStatus(ChatbotNeed need)
    {
        if (need.Language == "en") return "Looking for dishes that fit…";
        var what = need.Dish ?? (need.Traits.Count > 0 ? ChatbotNeeds.TraitPhrase(need.Traits[0]) : "món phù hợp");
        return $"Đang tìm {what}{(need.Near ? " gần bạn" : "")}…";
    }

    /// <summary>The reviewed lead for food results (dish or stall cards), or null when the turn found no food data.</summary>
    private static string? FoodLead(IReadOnlyList<ChatbotEvidence> evidence, ChatbotNeed need, string seed, string? style, string? aiLead = null)
    {
        if (evidence.LastOrDefault(e => e.Food is not null) is not { Food: { } outcome } food) return null;
        var stalls = food.Cards.Count(c => c.Kind == "stall");
        if (outcome.Count == 0 && stalls > 0)
            return need.Language == "en"
                ? $"No listed dish matched by name, but **{stalls} stalls** have related information:\n\n{ChatbotReplies.ListingNoteEn}"
                : $"Mình chưa thấy món này trong bảng giá, nhưng có **{stalls} quầy** có thông tin liên quan:\n\n{ChatbotReplies.ListingNote}";
        if (outcome.Request.Cheapest && CheapestLead(food.Cards, outcome, need.Language) is { } cheapest)
            return ChatbotReplies.Food(outcome, need.Context, need.Language, seed, style, cheapest);
        return ChatbotReplies.Food(outcome, need.Context, need.Language, seed, style, food.Tool == "public.food_suggest" ? aiLead : null);
    }

    /// <summary>
    /// "Món nào rẻ nhất?": name the cheapest dish (and any at the same price) with its price and stall,
    /// then the next ones, all copied from the dish cards, which are already in price order.
    /// </summary>
    public static string? CheapestLead(IReadOnlyList<ChatbotCard> cards, ChatbotFoodOutcome outcome, string language)
    {
        string? V(ChatbotCard c, string label) => c.Fields.FirstOrDefault(f => f.Label == label)?.Value;
        var dishes = cards.Where(c => c.Kind == "dish" && V(c, "Giá niêm yết") is not null).ToArray();
        if (dishes.Length == 0) return null;
        string Price(ChatbotCard c) => V(c, "Giá niêm yết")!.Replace(" / ", "/", StringComparison.Ordinal);
        string Amount(ChatbotCard c) => V(c, "Giá niêm yết")!.Split('/')[0].Trim();
        var en = language == "en";
        var lowest = dishes.TakeWhile(c => Amount(c) == Amount(dishes[0])).ToArray();
        var named = string.Join(en ? " and " : " và ", lowest.Select(c => $"**{c.Title}** ({Price(c)}" + (V(c, "Quầy") is { } stall ? (en ? $" at {stall})" : $" ở {stall})") : ")")));
        var limit = outcome.Request.BudgetMax is { } b && !outcome.Relaxed.Contains("budget") ? ChatbotNeeds.Money(b) : null;
        var next = dishes.Skip(lowest.Length).Take(3).Select(c => $"{c.Title} ({Price(c)}" + (V(c, "Quầy") is { } at ? $", {at})" : ")")).ToArray();
        return en
            ? $"The cheapest listed dish{(limit is null ? "" : $" up to {limit}")} {(lowest.Length > 1 ? "are" : "is")} {named}." + (next.Length > 0 ? $" Next: {string.Join(", ", next)}." : "")
            : $"Món rẻ nhất đang niêm yết{(limit is null ? "" : $" (không quá {limit})")} là {named}." + (next.Length > 0 ? $" Tiếp theo: {string.Join(", ", next)}." : "");
    }

    private static ChatbotError ProviderError(ChatbotProviderException error) => new(error.Category, error.Category switch
    {
        "provider_timeout" => "Dịch vụ AI phản hồi quá chậm. Bạn có thể thử lại; với ảnh, hãy chọn vùng cần hỏi rõ hơn.",
        "provider_quota" or "cooldown" => "Các kết nối AI khả dụng đang chạm giới hạn hoặc tạm nghỉ. Vui lòng thử lại sau ít phút.",
        "provider_configuration" or "provider_credentials" => "Kết nối AI chưa dùng được với cấu hình hiện tại. Vui lòng báo quản trị viên kiểm tra model và quyền API key.",
        "blocked_response" => "Dịch vụ AI không thể xử lý nội dung này. Hãy thử ảnh khác hoặc mô tả lại câu hỏi.",
        "output_limit" => "Câu trả lời vượt giới hạn một lượt. Hãy yêu cầu trả lời ngắn hơn.",
        "incomplete_response" => "Dịch vụ AI chưa trả về câu trả lời hoàn chỉnh. Bạn có thể thử lại hoặc hỏi bằng tên món.",
        "unexpected_tool_call" or "malformed_function_call" => "Dịch vụ AI gặp lỗi khi lập yêu cầu tra cứu. Bạn có thể thử lại hoặc nhập tên món.",
        _ => "Dịch vụ AI tạm thời không kết nối được. Vui lòng thử lại sau.",
    }, error.Transient);

    /// <summary>
    /// The signed-out assistant: reviewed guides, plus food suggestions from public listings (no model
    /// call, no history stored). Earlier questions come from the client and only refine the food need.
    /// </summary>
    public async Task<ChatbotMessage> GuestAsync(ChatbotGuestRequest request, CancellationToken ct)
    {
        RequireEnabled();
        if (!settings.GuestEnabled) throw new ChatbotException(403, "guest_disabled", "Vui lòng đăng nhập để dùng trợ lý.");
        ChatbotPrivacy.Validate(new(Guid.NewGuid().ToString(), request.Content, ResponseStyle: request.ResponseStyle, Location: request.Location), settings);
        var question = ChatbotPrivacy.Text(request.Content, settings.MaxQuestionCharacters);
        var earlier = (request.History ?? []).Where(h => h.Role == "user" && !string.IsNullOrWhiteSpace(h.Content)).TakeLast(4)
            .Select(h => new ChatbotNeeds.Turn(ChatbotPrivacy.Text(h.Content, 500), [], [])).ToArray();
        var need = ChatbotNeeds.Parse(question, Now, earlier);
        ChatbotMessage Reply(string content, IReadOnlyList<ChatbotSource> sources, IReadOnlyList<ChatbotCard> cards,
            IReadOnlyList<ChatbotAction> actions, IReadOnlyList<string> suggestions, string? layout = null, ChatbotUnderstood? understood = null) =>
            new(Guid.NewGuid().ToString("N"), "guest", Guid.NewGuid().ToString(), "ASSISTANT", "COMPLETED", content, true, sources, cards,
                actions.Concat(ChatbotNavigation.ForRole("GUEST")).DistinctBy(a => a.Id).Take(30).ToArray(), Now, Now, 0, 1,
                ResponseStyle: request.ResponseStyle, Suggestions: suggestions, Layout: layout, Understood: understood);

        if (ChatbotIntent.WeatherTalk(need, question) is { } weather)
            return Reply(ChatbotReplies.WeatherSmallTalk(weather, "GUEST", need.Language), [], [], [], ChatbotReplies.WeatherSuggestions(weather, "GUEST", need.Language));
        if (!need.IsFood && ChatbotIntent.Social(question) is { } social)
            return Reply(ChatbotReplies.Social(social, "GUEST", need.Language), [], [], [], ChatbotSuggestions.Starters("GUEST"));
        var inScope = need.IsFood || ChatbotScope.InScope(question);
        if (!inScope)
        {
            ChatbotTelemetry.OutOfScope.Add(1, new KeyValuePair<string, object?>("role", "GUEST"));
            return Reply(ChatbotScope.Refusal("GUEST"), [], [], [], ChatbotSuggestions.For("GUEST", question, []));
        }
        if (ChatbotIntent.StoreAsk("GUEST", question) is { } focus)
        {
            var stall = await tools.ExecuteAsync(ChatbotActor.Guest, "public.store", StoreArguments(question, focus), question, ct, request.Location);
            if (stall.Cards.Count > 0)
                return Reply(FactualAnswer([stall], request.ResponseStyle, question), [stall.Source], stall.Cards.Take(30).ToArray(), stall.Actions,
                    ChatbotSuggestions.For("GUEST", question, [stall]), ChatbotLayouts.For([stall]));
        }
        if (ChatbotIntent.FoodTurn("GUEST", need, question) is { } food)
        {
            var found = await tools.ExecuteAsync(ChatbotActor.Guest, food.Tool, food.Arguments, question, ct, request.Location);
            var lead = FoodLead([found], need, question, request.ResponseStyle) ?? FactualAnswer([found], request.ResponseStyle);
            return Reply(lead, [found.Source], found.Cards.Take(30).ToArray(), found.Actions,
                found.Food is { } outcome ? ChatbotSuggestions.ForFood(need, outcome, found.Cards) : ChatbotSuggestions.For("GUEST", question, [found]),
                ChatbotLayouts.For([found]),
                found.Tool == "public.food_suggest" && need.IsFood ? ChatbotNeeds.Chips(need, request.Location is not null) : null);
        }
        var evidence = knowledge.Evidence("GUEST", question);
        return Reply(BasicAnswer(ChatbotActor.Guest, question, [evidence], request.ResponseStyle), [evidence.Source], [], [],
            ChatbotSuggestions.For("GUEST", question, [], knowledge.Search("GUEST", question, 1)[0].Id));
    }

    /// <summary>
    /// The no-model answer (guests, or no AI provider): the best-matching reviewed guide, with the
    /// runner-up named so a near miss still points somewhere useful.
    /// </summary>
    private string BasicAnswer(ChatbotActor actor, string question, IReadOnlyList<ChatbotEvidence> evidence, string? style = null)
    {
        if (evidence.Any(e => e.Source.Kind == "LIVE_DATA")) return FactualAnswer(evidence, style, question);
        var guides = knowledge.Search(actor.Role, question, 3);
        var shown = guides.Take(style == "detailed" ? 3 : 1).ToArray();
        var body = string.Join("\n\n", shown.Select((g, i) => $"{(style == "steps" ? $"{i + 1}. " : "")}**{g.Title}**\n{g.Text}"));
        var more = guides.Skip(shown.Length).Select(g => g.Title).ToArray();
        return "Hướng dẫn StreetBiz:\n\n" + body
            + (more.Length > 0 ? $"\n\nCó thể bạn cũng quan tâm: {string.Join("; ", more)}." : "")
            + (actor.UserId == 0 ? "\n\nĐăng nhập để mình tra cứu hồ sơ, đơn hàng hay khoản phí của chính bạn." : "\n\nĐây là hướng dẫn chung; mình chưa tra cứu dữ liệu riêng của bạn trong câu trả lời này.");
    }

    /// <summary>A reviewed guide as the whole answer: its own words, optionally one sentence per step.</summary>
    private static string GuideAnswer(ChatbotGuide guide, ChatbotGuide? next, string? style)
    {
        var text = style == "steps"
            ? string.Join("\n", guide.Text.Split(". ", StringSplitOptions.RemoveEmptyEntries)
                .Select((sentence, i) => $"{i + 1}. {sentence.TrimEnd('.')}."))
            : guide.Text;
        return $"**{guide.Title}**\n\n{text}" + (next is null ? "" : $"\n\nCó thể bạn cũng quan tâm: **{next.Title}**.");
    }

    /// <summary>
    /// For a question whose usual guide was rated as not answering it: the related reviewed guides in
    /// one line each, and a request to say which part is needed. No model, so nothing is invented.
    /// </summary>
    private static string ClarifyAnswer(IReadOnlyList<ChatbotGuide> guides) =>
        "Câu hỏi này có thể thuộc vài phần khác nhau; mình muốn trả lời đúng điều bạn cần:\n\n"
        + string.Join("\n", guides.Select(g => $"- **{g.Title}**: {g.Text.Split(". ", 2)[0].TrimEnd('.')}."))
        + "\n\nBạn đang cần phần nào, hoặc đang gặp tình huống cụ thể gì (đang ở màn hình nào, đã làm đến bước nào)?";

    /// <summary>What an empty result means for the newer role lookups, said plainly instead of "no matching record".</summary>
    private static string? Empty(string tool) => tool switch
    {
        "customer.reports" => "Bạn **chưa gửi phản ánh nào** về quầy. Khi gặp quầy bán sai giá hoặc không treo bảng giá, bạn gửi phản ánh ngay ở trang quầy.",
        "vendor.menu" => "Bạn **chưa có món nào** trên bảng giá. Mở Gian hàng → Thực đơn để thêm món kèm ảnh, giá và đơn vị tính.",
        "admin.complaints" => "Hiện **không có khiếu nại đơn hàng nào** đang chờ quản trị nền tảng xem xét.",
        "ward.debtors" => "Hiện **không có hợp đồng nào nợ phí quá hạn** trong phường được phân công.",
        "ward.reports" => "Hiện **không có phản ánh nào của người dân** đang chờ xử lý trong phường.",
        "ward.hotspots" => "Phường **chưa có vi phạm nào được ghi nhận** để thống kê khu vực hay khung giờ.",
        "ward.risk_queue" => "[AI] Hiện **không có hồ sơ đang chờ** nào bị quy tắc đánh dấu cần xem kỹ. Đây chỉ là gợi ý tham khảo.",
        "vendor.tax" => "Chưa có số liệu thuế của bạn: chính sách thuế năm nay chưa được công bố hoặc bạn chưa có hồ sơ kinh doanh được duyệt. Mở **Thuế của tôi** để xem.",
        "ward.tax" => "Chưa có số liệu thuế hộ kinh doanh của phường: chính sách thuế năm nay chưa được công bố.",
        "admin.tax_policy" => "Chưa có chính sách thuế nào được công bố. Mở **Chính sách thuế** để công bố cho năm này.",
        "vendor.fees" => "Bạn **không có kỳ phí nào chưa thanh toán**.",
        "ward.violations" => "Không có vi phạm nào ở giai đoạn này trong phường được phân công.",
        "ward.rentals" => "Hiện **không có đơn thuê nào** trong hộp duyệt của phường.",
        "ward.registrations" => "Hiện **không có hồ sơ kinh doanh nào** trong hộp duyệt của phường.",
        "ward.renewals" => "Hiện **không có đề nghị gia hạn nào** trong hộp duyệt của phường.",
        _ => null,
    };

    /// <summary>Arguments for the named-stall lookup: the question itself is matched against stall names.</summary>
    private static string StoreArguments(string question, string focus) =>
        ChatbotJson.Serialize(new { name = ChatbotPrivacy.Text(question.Trim(), 100) is { Length: >= 2 } text ? text : "quầy", focus });

    /// <summary>A named-stall lookup only stands when a stall matched; otherwise the turn goes on as a food search.</summary>
    private static bool FoundStore(ChatbotEvidence store, List<ChatbotEvidence> evidence)
    {
        if (store.Cards.Count > 0) return true;
        evidence.Remove(store);
        return false;
    }

    private static string FactualAnswer(IReadOnlyList<ChatbotEvidence> evidence, string? style = null, string? question = null)
    {
        var live = evidence.Where(e => e.Source.Kind == "LIVE_DATA").ToArray();
        var cards = live.SelectMany(e => e.Cards).ToArray();
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        string Tip(IReadOnlyList<ChatbotEvidence> some) => ChatbotSummaries.NextStep(some, today) is { } tip ? "\n\n**Gợi ý:** " + tip : "";
        if (live.FirstOrDefault(e => e.Tool == "vendor.available_slots") is { } suggestions)
            return suggestions.Source.Title + Tip([suggestions]);
        if (live.All(e => e.Tool == "public.food"))
        {
            var stalls = cards.Select(c => c.Title).Distinct().Count();
            var open = cards.Where(c => c.Place?.IsOpenNow == true).Select(c => c.Title).Distinct().Count();
            return cards.Length == 0
                ? "Chưa tìm thấy quầy công khai niêm yết món này. Điều đó không có nghĩa là không ai bán; bạn có thể thử tên gọi khác hoặc mở Bản đồ người bán."
                : $"Tìm thấy **{stalls} quầy** niêm yết thông tin phù hợp" + (open > 0 ? $", trong đó {open} quầy đang trong giờ mở cửa." : ".")
                    + " Chạm vào thẻ để xem nhanh ảnh, giá và vị trí.\n\nThông tin niêm yết tại lúc tra cứu; chưa xác nhận quầy còn món hôm nay.";
        }
        if (cards.Length == 0 && live.Any(e => e.Tool == "account.next_steps"))
            return "Hiện **chưa có việc gấp**: không có khoản quá hạn, hợp đồng sắp hết hạn trong 30 ngày hay hồ sơ cần bổ sung, và hàng đợi không có mục tồn."
                + "\n\nDữ liệu phản ánh thời điểm tra cứu.";
        if (cards.Length == 0 && live.Length > 0 && Empty(live[0].Tool) is { } nothing)
            return nothing + "\n\nDữ liệu phản ánh thời điểm tra cứu.";
        if (cards.Length == 0)
            return live.Any(e => e.Tool == "ward.slot_permit")
                ? "Không tìm thấy ô này trong phường được phân công cho bạn. Hãy kiểm tra lại mã ô hoặc mở Tuần tra để quét QR tại chỗ.\n\nDữ liệu phản ánh thời điểm tra cứu."
                : "Lần tra cứu này không có bản ghi phù hợp trong phạm vi tài khoản của bạn. Bạn có thể mở màn hình nghiệp vụ để kiểm tra bộ lọc.";
        // Two lookups in one turn ("nợ bao nhiêu và thuế bao nhiêu"): each one's own lead, in the order they ran.
        // A period lookup run once per period ("tháng này so với tháng trước") gets one lead per period.
        var byTool = live.GroupBy(e => e.Tool is "ward.collection" or "customer.spending" ? e.Source.Id : e.Tool).Select(g => g.ToArray()).ToArray();
        var joined = byTool.Length > 1 ? byTool.Select(g => ChatbotSummaries.Lead(g, question)).OfType<string>().ToArray() : [];
        var summary = (joined.Length > 1 ? string.Join("\n\n", joined) : null)
            ?? ChatbotSummaries.Lead(live, question)
            ?? (cards.Length == 1
                ? "Đã tra cứu thông tin được phép xem. Chi tiết nằm trong thẻ bên dưới."
                : $"Đã tra cứu {cards.Length} mục trong phạm vi tài khoản của bạn. Đây là danh sách có giới hạn, không phải tổng toàn hệ thống. Chọn **Mở chi tiết** ở thẻ tương ứng để tiếp tục.");
        var next = live.Any(e => e.Tool.StartsWith("vendor.registr", StringComparison.Ordinal))
            ? "Mở hồ sơ để xem yêu cầu bổ sung hoặc lý do xử lý. Hồ sơ đã được duyệt mới đáp ứng điều kiện xét duyệt thuê ô; đăng ký không tự tạo đơn thuê."
            : live.Any(e => e.Tool is "vendor.finance" or "vendor.fees" or "vendor.penalties")
                ? "Mở Tài chính để kiểm tra từng khoản và hạn thanh toán. Trợ lý không tạo giao dịch; trạng thái thanh toán chỉ được xác nhận bởi máy chủ."
            : live.Any(e => e.Tool.StartsWith("vendor.contract", StringComparison.Ordinal))
                ? "Chọn hợp đồng cần xem để kiểm tra thời hạn và các chức năng gia hạn, chuyển địa điểm hoặc trả ô hiện có. Không suy ra hiệu lực giấy phép chỉ từ lịch sử này."
            : live.Any(e => e.Tool.StartsWith("ward.", StringComparison.Ordinal))
                ? "Mở màn hình nghiệp vụ để đối chiếu hồ sơ/chứng cứ gốc. Việc duyệt, từ chối, đình chỉ và xử phạt vẫn do cán bộ có thẩm quyền quyết định."
            : live.Any(e => e.Tool.StartsWith("admin.", StringComparison.Ordinal))
                ? "Mở mục tương ứng để xem xét trong phạm vi vận hành nền tảng. Quản trị nền tảng không thay cán bộ phường quyết định tuân thủ vỉa hè."
            : "Mở mục tương ứng để xem thông tin chi tiết và thực hiện bước tiếp theo.";
        return summary + Tip(live) + (style == "detailed" ? "\n\n" + next : style == "steps" ? "\n\nBạn có thể theo checklist bên dưới để tiếp tục. Đây là hướng dẫn đối chiếu, chưa xác nhận việc nào đã hoàn tất." : "")
            + "\n\nDữ liệu phản ánh thời điểm tra cứu.";
    }
}
