using System.Text.RegularExpressions;

namespace ZoomCheck.Vision.Models;

/// <summary>
/// One observable tile state. Only labels with <see cref="Advisory"/> can lead to a message.
/// <see cref="PrivateTemplate"/> may use <c>{name}</c> (operator queue only);
/// <see cref="BroadcastTemplate"/> is sent to the whole meeting chat and must not name anyone.
/// </summary>
public sealed record VisionLabel(
    string Id,
    string Description,
    bool Advisory,
    string PrivateTemplate = "",
    string BroadcastTemplate = "")
{
    public const string Present = "present";
    public const string Away = "away";
    public const string CameraOff = "camera_off";
    public const string Unreadable = "unreadable";

    /// <summary>
    /// Shipped defaults: observable presence states only. Emotion, attention, drowsiness and
    /// gaze are deliberately absent (EU AI Act Art. 5(1)(f); Zoom Acceptable Use Guidelines).
    /// </summary>
    public static IReadOnlyList<VisionLabel> Defaults { get; } =
    [
        new(Present, "A person (head and shoulders or body) is visible in the video tile.", Advisory: false),
        new(Away, "Live video with no person in it: only an empty chair, desk, wall or room is visible.", Advisory: true,
            PrivateTemplate: "{name}님, 지금 화면에 보이지 않아요. 수강 중이시면 화면 앞으로 와 주세요.",
            BroadcastTemplate: "화면에 보이지 않는 분은 출석 확인을 위해 화면 앞으로 와 주세요."),
        new(CameraOff, "No live video: the tile is a dark card showing only the participant's name, initials or a profile picture.", Advisory: true,
            PrivateTemplate: "{name}님, 카메라가 꺼져 있어요. 출석 확인을 위해 카메라를 켜 주세요.",
            BroadcastTemplate: "카메라가 꺼져 있는 분은 출석 확인을 위해 카메라를 켜 주세요."),
        new(Unreadable, "You cannot tell which state applies.", Advisory: false),
    ];

    private static readonly Regex IdPattern = new("^[a-z][a-z0-9_]{0,31}$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Validates a configured label set and guarantees the <c>unreadable</c> fallback exists.
    /// </summary>
    public static IReadOnlyList<VisionLabel> Validate(IReadOnlyList<VisionLabel>? configured)
    {
        if (configured is null || configured.Count == 0)
        {
            return Defaults;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var label in configured)
        {
            if (!IdPattern.IsMatch(label.Id) || !seen.Add(label.Id))
            {
                throw new ArgumentException($"Vision label id '{label.Id}' must be unique, lowercase and match {IdPattern}.");
            }
            if (string.IsNullOrWhiteSpace(label.Description))
            {
                throw new ArgumentException($"Vision label '{label.Id}' needs a description for the model.");
            }
            if (label.BroadcastTemplate.Contains("{name}", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Vision label '{label.Id}': a broadcast goes to everyone and must not contain {{name}}.");
            }
            if (label.Advisory && string.IsNullOrWhiteSpace(label.PrivateTemplate))
            {
                throw new ArgumentException($"Vision label '{label.Id}' can trigger advisories and needs a PrivateTemplate.");
            }
            if (label.Id == Unreadable && label.Advisory)
            {
                throw new ArgumentException("The unreadable label can never trigger an advisory.");
            }
        }

        return seen.Contains(Unreadable)
            ? configured
            : [.. configured, Defaults.Single(label => label.Id == Unreadable)];
    }
}
