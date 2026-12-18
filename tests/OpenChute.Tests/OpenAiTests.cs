using System.Net;
using System.Text;
using System.Text.Json;
using OpenChute.Core;

namespace OpenChute.Tests;

public sealed class OpenAiTests
{
    private const string FinalText = """{"kind":"answer","message":"Ready","control_id":null,"text":null,"rect":null}""";

    [Fact]
    public async Task SendsScopedInputAndUsesOnlyTheCompletedResult()
    {
        var turn = new TurnRequest("Open it", AssistantMode.Assist, "data:image/jpeg;base64,AAAA", [],
            new ConversationTurn("Find the queue", "Queue details identified."));
        using var client = new HttpClient(new Transport(async (request, token) =>
        {
            Assert.Equal("https://api.openai.com/v1/responses", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer test-key", request.Headers.Authorization!.ToString());
            using var data = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.True(data.RootElement.GetProperty("stream").GetBoolean());
            Assert.False(data.RootElement.GetProperty("store").GetBoolean());
            var content = data.RootElement.GetProperty("input")[0].GetProperty("content");
            Assert.Equal("data:image/jpeg;base64,AAAA", content[1].GetProperty("image_url").GetString());
            using var scopedInput = JsonDocument.Parse(content[0].GetProperty("text").GetString()!);
            Assert.Equal("Open it", scopedInput.RootElement.GetProperty("request").GetString());
            Assert.Equal("Assist", scopedInput.RootElement.GetProperty("mode").GetString());
            Assert.Equal("Find the queue", scopedInput.RootElement.GetProperty("previous_turn").GetProperty("Request").GetString());
            Assert.Equal(JsonValueKind.False, data.RootElement.GetProperty("text").GetProperty("format")
                .GetProperty("schema").GetProperty("additionalProperties").ValueKind);
            return StreamResponse("data: {\"type\":\"response.output_text.delta\",\"delta\":\"untrusted\"}\n\n" +
                CompletedFrame(FinalText));
        }));

        var result = await new OpenAiAssistant(client, "test-key", OpenAiAssistant.DefaultModel)
            .ProposeAsync(turn, CancellationToken.None);
        Assert.Equal("Ready", result.Message);
    }

    [Fact]
    public async Task ChatGptPlanUsesSupportedResponsesRequestFields()
    {
        using var client = new HttpClient(new Transport(async (request, token) =>
        {
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.False(payload.RootElement.TryGetProperty("max_output_tokens", out _));
            Assert.False(payload.RootElement.GetProperty("store").GetBoolean());
            Assert.True(payload.RootElement.GetProperty("stream").GetBoolean());
            return StreamResponse(CompletedFrame(FinalText));
        }));

        var assistant = new OpenAiAssistant(client, "synthetic-plan-token", "gpt-6.2-sol", chatGptPlan: true);
        var proposal = await assistant.ProposeAsync(new("Read", AssistantMode.Assist,
            "data:image/jpeg;base64,AAAA", [], Workflow: true), CancellationToken.None);
        Assert.Equal("Ready", proposal.Message);
    }

    [Fact]
    public async Task CarriesOneAuthorizedPriorWindowObservationAcrossApps()
    {
        using var client = new HttpClient(new Transport(async (request, token) =>
        {
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var content = payload.RootElement.GetProperty("input")[0].GetProperty("content");
            Assert.Equal(3, content.GetArrayLength());
            Assert.Equal("data:image/jpeg;base64,AAAA", content[1].GetProperty("image_url").GetString());
            Assert.Equal("data:image/jpeg;base64,BBBB", content[2].GetProperty("image_url").GetString());
            using var context = JsonDocument.Parse(content[0].GetProperty("text").GetString()!);
            Assert.Equal("Queue dashboard", context.RootElement.GetProperty("previous_window").GetProperty("title").GetString());
            Assert.Equal(0, context.RootElement.GetProperty("controls").GetArrayLength());
            return StreamResponse(CompletedFrame(FinalText));
        }));
        var assistant = new OpenAiAssistant(client, "synthetic-token", "gpt-6.2-sol", chatGptPlan: true);
        await assistant.ProposeAsync(new("Draft the handoff", AssistantMode.Assist, "data:image/jpeg;base64,AAAA", [],
            Workflow: true, PriorWindow: new("Queue dashboard", [], "data:image/jpeg;base64,BBBB")), CancellationToken.None);
    }

    [Theory]
    [InlineData("response.failed")]
    [InlineData("response.incomplete")]
    [InlineData("error")]
    public async Task FailingEventsNeverProduceAnAction(string kind)
    {
        using var data = new MemoryStream(Encoding.UTF8.GetBytes(
            $"data: {{\"type\":\"{kind}\"}}\n\n" + CompletedFrame(FinalText)));
        await Assert.ThrowsAsync<ProviderException>(() =>
            OpenAiAssistant.ReadCompletedOutputAsync(data, CancellationToken.None));
    }

    [Fact]
    public async Task DisconnectedStreamDoesNotUsePartialOutput()
    {
        using var data = new MemoryStream(Encoding.UTF8.GetBytes(
            "data: {\"type\":\"response.output_text.delta\",\"delta\":\"click\"}\n\n"));
        await Assert.ThrowsAsync<ProviderException>(() =>
            OpenAiAssistant.ReadCompletedOutputAsync(data, CancellationToken.None));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.PaymentRequired)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task ProviderErrorsDoNotLeakResponseBodies(HttpStatusCode status)
    {
        using var client = new HttpClient(new Transport((_, _) => Task.FromResult(
            new HttpResponseMessage(status) { Content = new StringContent("Bearer sensitive-test-value") })));
        var assistant = new OpenAiAssistant(client, "test-key", OpenAiAssistant.DefaultModel);
        var problem = await Assert.ThrowsAsync<ProviderException>(() => assistant.ProposeAsync(
            new("Guide", AssistantMode.Guide, "data:image/jpeg;base64,AAAA", []), CancellationToken.None));
        Assert.Equal(status, problem.Status);
        Assert.DoesNotContain("sensitive-test-value", problem.Message);
    }

    [Fact]
    public void ProposalRecoveryIsBoundedAndHonorsProviderLimits()
    {
        Assert.NotNull(ProposalRetry.For(new JsonException("malformed"), 0));
        Assert.NotNull(ProposalRetry.For(new InvalidDataException("invalid control"), 1));
        Assert.Null(ProposalRetry.For(new JsonException("malformed"), 2));
        Assert.Null(ProposalRetry.For(new ProviderException("refused"), 0));
        Assert.Null(ProposalRetry.For(new ProviderException("limit", HttpStatusCode.TooManyRequests), 0));
        Assert.Null(ProposalRetry.For(new OperationCanceledException(), 0));
        var overload = new ProviderException("overloaded", HttpStatusCode.ServiceUnavailable,
            retryable: true, retryAfter: TimeSpan.FromSeconds(3));
        Assert.Equal(TimeSpan.FromSeconds(3), ProposalRetry.For(overload, 0)!.Delay);
        Assert.Null(ProposalRetry.For(new ProviderException("overloaded", retryable: true,
            retryAfter: TimeSpan.FromMinutes(2)), 0));
    }

    [Theory]
    [InlineData("max_output_tokens", true)]
    [InlineData("content_filter", false)]
    public async Task IncompleteResponsesOnlyRetryForRecoverableTokenLimits(string reason, bool retryable)
    {
        using var data = new MemoryStream(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            type = "response.incomplete",
            response = new { incomplete_details = new { reason } }
        }).Insert(0, "data: ") + "\n\n"));
        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            OpenAiAssistant.ReadCompletedOutputAsync(data, CancellationToken.None));
        Assert.Equal(retryable, ProposalRetry.For(error, 0) is not null);
    }

    [Fact]
    public async Task FreshObservationCarriesRecoveryContextWithoutReplayingAnAction()
    {
        using var client = new HttpClient(new Transport(async (request, token) =>
        {
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var content = payload.RootElement.GetProperty("input")[0].GetProperty("content");
            using var turn = JsonDocument.Parse(content[0].GetProperty("text").GetString()!);
            Assert.Equal("No action was sent.", turn.RootElement.GetProperty("previous_proposal_error").GetString());
            Assert.Single(turn.RootElement.GetProperty("steps").EnumerateArray());
            return StreamResponse(CompletedFrame(FinalText));
        }));
        var assistant = new OpenAiAssistant(client, "synthetic-key", OpenAiAssistant.DefaultModel);
        var result = await assistant.ProposeAsync(new("Continue", AssistantMode.Assist, "data:image/png;base64,AAAA", [],
            Workflow: true, Steps: [new(1, "click", "Window", "Dispatched")],
            PreviousProposalError: "No action was sent."), CancellationToken.None);
        Assert.Equal("Ready", result.Message);
    }

    [Fact]
    public async Task ServerFailureReportsRetryAfterForProposalRecovery()
    {
        using var client = new HttpClient(new Transport((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(4));
            return Task.FromResult(response);
        }));
        var assistant = new OpenAiAssistant(client, "synthetic-key", OpenAiAssistant.DefaultModel);
        var error = await Assert.ThrowsAsync<ProviderException>(() => assistant.ProposeAsync(
            new("Guide", AssistantMode.Guide, "data:image/png;base64,AAAA", []), CancellationToken.None));
        Assert.Equal(TimeSpan.FromSeconds(4), ProposalRetry.For(error, 0)!.Delay);
    }

    [Fact]
    public async Task TranscriptionSendsOnlyTheWaveAndModel()
    {
        using var client = new HttpClient(new Transport(async (request, token) =>
        {
            Assert.Equal("https://api.openai.com/v1/audio/transcriptions", request.RequestUri!.AbsoluteUri);
            string form = await request.Content!.ReadAsStringAsync(token);
            Assert.Contains("gpt-transcribe", form);
            Assert.Contains("request.wav", form);
            Assert.Equal("Bearer test-key", request.Headers.Authorization!.ToString());
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"text":"  hello  "}""") };
        }));

        Assert.Equal("hello", await OpenAiAssistant.TranscribeAsync(client, "test-key", [1, 2, 3],
            CancellationToken.None));
    }

    private static HttpResponseMessage StreamResponse(string sse) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(sse, Encoding.UTF8, "text/event-stream")
    };

    private static string CompletedFrame(string final) => "data: " + JsonSerializer.Serialize(new
    {
        type = "response.completed",
        response = new { output = new[] { new { type = "message", content = new[] { new { type = "output_text", text = final } } } } }
    }) + "\n\n";

    private sealed class Transport(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(request, cancellationToken);
    }
}
