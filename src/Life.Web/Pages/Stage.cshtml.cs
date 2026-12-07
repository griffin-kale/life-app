using Life.Web.Auth;
using Life.Web.Bearings;
using Life.Web.Compass;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>One stage: the questions, then Claude's evaluation with suggestions to take over one by one.</summary>
public sealed class StageModel(BearingRepository bearings, CompassRepository compass) : PageModel
{
    public Stage Stage { get; private set; } = BearingRules.Stages[0];

    public Assessment? Latest { get; private set; }

    /// <summary>Shown when the page opens to answer again, or after a refused form.</summary>
    public bool Answering { get; private set; }

    public IReadOnlyDictionary<string, IReadOnlyList<string>> Form { get; private set; } = new Dictionary<string, IReadOnlyList<string>>();

    public IReadOnlyDictionary<string, int> Ratings { get; private set; } = new Dictionary<string, int>();

    public string? Message { get; private set; }

    public string? Taken { get; private set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task<IActionResult> OnGetAsync(int number, [FromQuery] bool again, CancellationToken cancellationToken)
    {
        if (!await LoadAsync(number, cancellationToken).ConfigureAwait(false))
        {
            return NotFound();
        }

        Answering = again || Latest is null;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int number, CancellationToken cancellationToken)
    {
        if (BearingRules.Find(number) is null)
        {
            return NotFound();
        }

        var form = Request.Form.ToDictionary(f => f.Key, f => (IReadOnlyList<string>)[.. f.Value.Select(v => v ?? "")]);
        if (await bearings.SubmitAsync(UserId, number, form, cancellationToken).ConfigureAwait(false) is null)
        {
            await LoadAsync(number, cancellationToken).ConfigureAwait(false);
            Message = "Tipp bei jedem Lebensbereich eine Stufe an.";
            Answering = true;
            Form = form;
            return Page();
        }

        return Redirect($"/bearings/{number}");
    }

    public async Task<IActionResult> OnPostAgainAsync(int number, CancellationToken cancellationToken)
    {
        await bearings.EvaluateAgainAsync(UserId, number, cancellationToken).ConfigureAwait(false);
        return Redirect($"/bearings/{number}");
    }

    public async Task<IActionResult> OnPostTakeAsync(int number, [FromForm] int index, CancellationToken cancellationToken)
    {
        if (BearingRules.Find(number) is null)
        {
            return NotFound();
        }

        Message = await bearings.TakeOverAsync(UserId, number, index, cancellationToken).ConfigureAwait(false);
        await LoadAsync(number, cancellationToken).ConfigureAwait(false);
        Taken = Message is null ? "Übernommen." : null;
        return Page();
    }

    public string Text(string code) => Form.TryGetValue(code + "_text", out var value) && value.Count > 0 ? value[0] : Latest?.Answers[code]?["text"]?.GetValue<string>() ?? "";

    public bool Chosen(string code, string option)
        => Form.Count > 0 ? Form.TryGetValue(code, out var picked) && picked.Contains(option) : Latest?.Answers[code]?["choice"] is System.Text.Json.Nodes.JsonArray choice && choice.Any(c => c!.GetValue<string>() == option);

    public int? Rating(string code)
        => Form.TryGetValue(code, out var value) && value.Count > 0 && int.TryParse(value[0], System.Globalization.CultureInfo.InvariantCulture, out var typed) ? typed : Ratings.TryGetValue(code, out var stored) ? stored : null;

    private async Task<bool> LoadAsync(int number, CancellationToken cancellationToken)
    {
        if (BearingRules.Find(number) is not { } stage)
        {
            return false;
        }

        Stage = stage;
        Latest = await bearings.LatestAsync(UserId, number, cancellationToken).ConfigureAwait(false);
        Ratings = (await compass.StateAsync(UserId, cancellationToken).ConfigureAwait(false)).Ratings;
        return true;
    }
}
