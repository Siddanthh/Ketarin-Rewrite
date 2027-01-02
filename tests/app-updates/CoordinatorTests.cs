using Ketarin;

internal static class CoordinatorTests
{
    internal static async Task Run()
    {
        var message = new HelperRequest(new UpdateHandoff(12, 34, "v1.0.0", "v2.0.0", false), new string('A', 64), null);
        using var reply = new StringWriter();
        if (await message.AcceptAsync(new StringReader(message.Consent), reply, default) ||
            reply.ToString().TrimEnd() != message.Accepted)
            throw new Exception("An acknowledged but refused close authorized an update.");
        if (!await message.AcceptAsync(new StringReader(message.Consent + "\n" + message.Closed), TextWriter.Null, default))
            throw new Exception("Confirmed shutdown was rejected.");
        using var expired = new CancellationTokenSource();
        expired.Cancel();
        try
        {
            await message.AcceptAsync(new StringReader(message.Consent), TextWriter.Null, expired.Token);
            throw new Exception("Expired update consent was accepted.");
        }
        catch (OperationCanceledException) { }
        var coordinator = new UpdateCoordinator();
        foreach (var scenario in new[] { "active", "download failed", "cancelled", "busy after download",
            "helper failed", "busy after helper", "declined", "busy during prompt", "close refused", "helper expired during save", "accepted" })
        {
            using var cancellation = new CancellationTokenSource();
            var idle = scenario != "active";
            var calls = new List<string>();
            var result = false;
            try
            {
                result = await coordinator.RunAsync(() => idle, ct =>
                {
                    calls.Add("download");
                    if (coordinator.Closing) throw new Exception("Blocked work before final shutdown.");
                    if (scenario == "download failed") throw new IOException("fixture");
                    if (scenario == "busy after download") idle = false;
                    if (scenario == "cancelled") cancellation.Cancel();
                    ct.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                }, _ =>
                {
                    calls.Add("helper");
                    if (scenario == "helper failed") throw new IOException("fixture");
                    if (scenario == "busy after helper") idle = false;
                    return Task.CompletedTask;
                }, () =>
                {
                    calls.Add("prompt");
                    if (scenario == "busy during prompt") idle = false;
                    return scenario != "declined";
                }, () =>
                {
                    if (!coordinator.Closing) throw new Exception("Shutdown gate missing.");
                    calls.Add("close");
                    return scenario is not ("close refused" or "helper expired during save");
                }, () => calls.Add("consent"), cancellation.Token);
                if (scenario.EndsWith("failed")) throw new Exception("Lost preparation failure.");
            }
            catch (IOException e) when (e.Message == "fixture" && scenario.EndsWith("failed")) { }
            var expected = scenario switch
            {
                "active" => "",
                "cancelled" or "download failed" or "busy after download" => "download",
                "helper failed" or "busy after helper" => "download helper",
                "declined" or "busy during prompt" => "download helper prompt",
                "close refused" or "helper expired during save" => "download helper prompt close",
                _ => "download helper prompt close consent"
            };
            if (string.Join(" ", calls) != expected || result != (scenario == "accepted") ||
                coordinator.Preparing || coordinator.Closing)
                throw new Exception($"Unexpected shutdown flow: {scenario}");
        }
    }
}
