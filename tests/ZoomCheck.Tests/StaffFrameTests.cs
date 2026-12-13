using System.Text.Json;
using ZoomCheck.Backend.Services;
using ZoomCheck.Core.Enums;
using ZoomCheck.Core.Models;

namespace ZoomCheck.Tests;

public class StaffFrameTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    private static BoardPersonStatus Person(string id, string group, bool excluded = false) =>
        new(id, "01", "Sample", "private-org", group, AttendanceState.Present,
            MatchConfidence.Verified, "private-evidence", Now, null, 1, 1, IsExcluded: excluded);

    private static RosterPerson Contact(string id, string email) =>
        new(id, "01", "Sample", "", email, "", "private-org", ["private-alias"]);

    private static ParticipantEvent Event(string? id, ParticipantEventType type = ParticipantEventType.Joined) =>
        new("private-event", "private-meeting", Now, type, "private-name", "private-name",
            "private-zoom@example.invalid", MatchConfidence.Verified, id, "private-source",
            "private-answer", "private-connection", PreviousParticipantName: "private-previous");

    [Fact]
    public void Only_visible_roster_contacts_and_activity_reach_the_reader()
    {
        var board = new AttendanceBoard("private-meeting", Now,
            [Person("private-a", "A"), Person("private-b", "B"), Person("private-c", "A", true)], [],
            [Event(null), Event("private-b"), Event("private-c"), Event("private-a", ParticipantEventType.NameChanged)],
            new Dictionary<MatchConfidence, int>());
        RosterPerson[] roster = [Contact("private-a", "sample@example.invalid"),
            Contact("private-b", "private-b@example.invalid"), Contact("private-c", "private-c@example.invalid")];
        var members = new Dictionary<string, int>();
        var bytes = ZoomRelayService.StaffFrame(board, roster, "A", Now, members);
        Assert.NotNull(bytes);
        using var data = JsonDocument.Parse(bytes);
        var frame = data.RootElement;
        Assert.DoesNotContain("private", frame.GetRawText());
        var person = Assert.Single(frame.GetProperty("people").EnumerateArray());
        Assert.Equal("sample@example.invalid", person.GetProperty("email").GetString());
        Assert.Equal("", person.GetProperty("phone").GetString());
        var activity = Assert.Single(frame.GetProperty("activity").EnumerateArray());
        Assert.Equal(person.GetProperty("key").GetInt32(), activity.GetProperty("key").GetInt32());
        Assert.Equal("NameChanged", activity.GetProperty("type").GetString());
        Assert.Equal(3, activity.EnumerateObject().Count());
        var changed = board with { People = [Person("private-b", "A"), Person("private-c", "A")] };
        Assert.Null(ZoomRelayService.StaffFrame(changed, roster, "A", Now, members));
    }

    [Fact]
    public void Absent_contact_never_falls_back_to_a_zoom_address_or_another_row_with_the_same_name()
    {
        var board = new AttendanceBoard("private-meeting", Now, [Person("missing", "A")], [],
            [Event("missing")], new Dictionary<MatchConfidence, int>());
        var bytes = ZoomRelayService.StaffFrame(board, [Contact("other", "private@example.invalid")], "", Now, new());
        Assert.NotNull(bytes);
        using var data = JsonDocument.Parse(bytes);
        Assert.Equal("", data.RootElement.GetProperty("people")[0].GetProperty("email").GetString());
        Assert.DoesNotContain("private", data.RootElement.GetRawText());
    }
}
