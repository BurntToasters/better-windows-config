using Bwc.Gpo.Pol;
using Bwc.Policy.Admx;
using Bwc.Policy.Model;
using static Bwc.Policy.Tests.PolicyModelTestSupport;

namespace Bwc.Policy.Tests;

/// <summary>
/// The state and the records of policies whose value, lists and elements meet at one value name. The rules and where they
/// come from are in docs/failure-modes/policy-state.md section 18; a test names the item it checks.
/// </summary>
[TestClass]
public sealed class PolicyClassicStateRuleTests
{
    private const string Key = @"Software\Policies\T";
    private const string ItemKey = @"Software\Policies\T\Items";
    private const int HeaderSize = 8;

    private static readonly TempTemplates Templates = new();
    private static readonly Lazy<TemplateSet> Set = new(LoadTemplates);

    [ClassCleanup]
    public static void RemoveTemplates() => Templates.Dispose();

    private static string Policy(string name, string attributes, string body) => $"""
        <policy name="{name}" class="Machine" displayName="$(string.P)" key="{Key}" {attributes}>
          <parentCategory ref="Root" /><supportedOn ref="SUP" />
          {body}
        </policy>
        """;

    private static string Value(string element, uint number) => $"""<{element}><decimal value="{number}" /></{element}>""";

    private static string Item(string name, string value, string key = Key) =>
        $"""<item key="{key}" valueName="{name}"><value>{value}</value></item>""";

    private static TemplateSet LoadTemplates()
    {
        const string choices = """
            <item displayName="$(string.P)"><value><decimal value="0" /></value></item>
            <item displayName="$(string.P)"><value><decimal value="1" /></value></item>
            <item displayName="$(string.P)"><value><decimal value="2" /></value></item>
            """;
        const string channels = """
            <item displayName="$(string.P)"><value><delete /></value></item>
            <item displayName="$(string.P)"><value><string>stable</string></value></item>
            """;
        var both = Value("enabledValue", 1) + Value("disabledValue", 0);
        var itemsOn = "<enabledList>" + Item("One", "<decimal value=\"1\" />", ItemKey) + Item("Two", "<string>on</string>", ItemKey) + "</enabledList>";
        Templates.AddSimple(
            "Rules",
            "T.Rules",
            string.Concat(
                Policy("SharedNumber", "valueName=\"Shared\"", "<elements><decimal id=\"E\" valueName=\"Shared\" /></elements>"),
                Policy("SharedChoice", "valueName=\"Shared\"", "<elements><enum id=\"E\" valueName=\"Shared\">" + choices + "</enum></elements>"),
                Policy("SharedChannel", "valueName=\"Shared\"", "<elements><enum id=\"E\" valueName=\"Shared\">" + channels + "</enum></elements>"),
                Policy("SharedLines", "valueName=\"Shared\"", "<elements><multiText id=\"E\" valueName=\"Shared\" /></elements>"),
                Policy("DeclaredChoice", "valueName=\"Shared\"", both + "<elements><enum id=\"E\" valueName=\"Shared\">" + choices + "</enum></elements>"),
                Policy(
                    "DeclaredChoiceLists",
                    "valueName=\"Shared\"",
                    both + "<elements><enum id=\"E\" valueName=\"Shared\">"
                    + "<item displayName=\"$(string.P)\">" + Value("value", 1) + "<valueList>" + Item("First", "<decimal value=\"1\" />") + "</valueList></item>"
                    + "<item displayName=\"$(string.P)\">" + Value("value", 2) + "<valueList>" + Item("Second", "<decimal value=\"1\" />") + "</valueList></item>"
                    + "</enum></elements>"),
                Policy(
                    "DeclaredBoxLists",
                    "valueName=\"Shared\"",
                    both + "<elements><boolean id=\"E\" valueName=\"Shared\">" + Value("trueValue", 1) + Value("falseValue", 7)
                    + "<trueList>" + Item("On", "<decimal value=\"1\" />") + "</trueList><falseList>" + Item("Off", "<decimal value=\"1\" />")
                    + Item("Shared", "<decimal value=\"8\" />") + "</falseList></boolean></elements>"),
                Policy(
                    "DeclaredBoxOnList",
                    "valueName=\"Shared\"",
                    both + "<elements><boolean id=\"E\" valueName=\"Shared\"><trueList>" + Item("On", "<decimal value=\"1\" />") + "</trueList></boolean></elements>"),
                Policy(
                    "DeclaredInOtherList",
                    "valueName=\"Shared\"",
                    both + "<elements><enum id=\"E\" valueName=\"Other\">"
                    + "<item displayName=\"$(string.P)\">" + Value("value", 1) + "<valueList>" + Item("Shared", "<decimal value=\"1\" />") + "</valueList></item>"
                    + "</enum></elements>"),
                Policy("GateAndText", "valueName=\"Gate\"", "<elements><text id=\"E\" valueName=\"Text\" /></elements>"),
                Policy(
                    "Logging",
                    string.Empty,
                    "<disabledList>" + Item("LogDropped", "<string>0</string>") + Item("LogConnections", "<string>0</string>") + "</disabledList>"
                    + "<elements><boolean id=\"Dropped\" valueName=\"LogDropped\">" + Value("trueValue", 1) + Value("falseValue", 0) + "</boolean>"
                    + "<boolean id=\"Connections\" valueName=\"LogConnections\">" + Value("trueValue", 1) + Value("falseValue", 0) + "</boolean>"
                    + "<text id=\"Path\" valueName=\"LogPath\" /><decimal id=\"Size\" valueName=\"LogSize\" /></elements>"),
                Policy(
                    "Timeout",
                    string.Empty,
                    "<disabledList>" + Item("Timeout", "<string>0</string>") + "</disabledList><elements><enum id=\"E\" valueName=\"Timeout\">" + choices + "</enum></elements>"),
                Policy(
                    "Source",
                    string.Empty,
                    "<enabledList>" + Item("Use", "<decimal value=\"1\" />") + "</enabledList><disabledList>" + Item("Use", "<decimal value=\"0\" />")
                    + "</disabledList><elements><text id=\"E\" valueName=\"Server\" /></elements>"),
                Policy(
                    "Channel",
                    string.Empty,
                    "<elements><enum id=\"First\" valueName=\"First\">" + channels + "</enum><enum id=\"Second\" valueName=\"Second\">" + channels + "</enum></elements>"),
                Policy("GateAndBox", "valueName=\"Gate\"", both + "<elements><boolean id=\"E\" valueName=\"Box\">" + Value("trueValue", 5) + Value("falseValue", 9) + "</boolean></elements>"),
                Policy(
                    "BoxLists",
                    "valueName=\"Gate\"",
                    "<elements><boolean id=\"Both\" valueName=\"Both\"><trueList>" + Item("BothOn", "<decimal value=\"1\" />") + "</trueList><falseList>"
                    + Item("BothOff", "<decimal value=\"1\" />") + "</falseList></boolean><boolean id=\"OnOnly\" valueName=\"OnOnly\"><trueList>"
                    + Item("OnlyOn", "<decimal value=\"1\" />") + "</trueList></boolean></elements>"),
                Policy("GateAndItems", "valueName=\"Gate\"", Value("enabledValue", 1) + itemsOn)),
            """<string id="P">P</string>""");
        var set = Templates.Load();
        FailureAssert.None(set);
        return set;
    }

    private static PolicyDefinition P(string name) => Set.Value.FindPolicy("T.Rules", name) ?? throw new AssertFailedException(name);

    private static PolicyStateSnapshot Read(string name, params byte[][] records) => PolicyStateReader.Read(P(name), Parse(records));

    private static PolDocument Saved(string name, PolicyEdit edit, params byte[][] start)
    {
        var document = Parse(start);
        var result = PolicyStateWriter.Apply(P(name), document, edit);
        Assert.IsTrue(result.IsValid, name + ": " + string.Join(", ", result.Problems));
        return Reload(document);
    }

    [TestMethod]
    public void SharedValueName_AnyNonzeroNumberIsEnabled_WithItsElement()
    {
        // Item 1. The scan time of the capture: DWORD 120 at the one value name.
        var time = Saved("SharedNumber", PolicyEdit.Enabled(("E", ElementValue.FromNumber(120))));
        AssertBytes(time, RecDw(Key, "Shared", 120));
        var read = PolicyStateReader.Read(P("SharedNumber"), time);
        Assert.AreEqual(PolicyState.Enabled, read.State);
        Assert.AreEqual(new NumberValue(120), read.Elements["E"]);

        // The third item of the scan day.
        var day = Saved("SharedChoice", PolicyEdit.Enabled(("E", ElementValue.FromChoice(2))));
        AssertBytes(day, RecDw(Key, "Shared", 2));
        var readDay = PolicyStateReader.Read(P("SharedChoice"), day);
        Assert.AreEqual(PolicyState.Enabled, readDay.State);
        Assert.AreEqual(new ChoiceValue(2), readDay.Elements["E"]);

        // An element of another name does not change the rule for the value of the policy.
        Assert.AreEqual(PolicyState.Enabled, Read("GateAndText", RecDw(Key, "Gate", 2)).State);
        Assert.AreEqual(PolicyState.Disabled, Read("GateAndText", RecDw(Key, "Gate", 0), RecSz(Key, "Text", "a")).State);
    }

    [TestMethod]
    public void SharedValueName_ZeroIsDisabled_AsInClassic()
    {
        // Item 2.
        var time = Saved("SharedNumber", PolicyEdit.Enabled(("E", ElementValue.FromNumber(0))));
        AssertBytes(time, RecDw(Key, "Shared", 0));
        Assert.AreEqual(PolicyState.Disabled, PolicyStateReader.Read(P("SharedNumber"), time).State);
        Assert.AreEqual(PolicyState.Disabled, Read("SharedChoice", RecDw(Key, "Shared", 0)).State);
    }

    [TestMethod]
    public void SharedValueName_DisabledAndNotConfiguredReadBack()
    {
        foreach (var name in new[] { "SharedNumber", "SharedChoice", "SharedLines" })
        {
            var off = Saved(name, PolicyEdit.Disabled, RecDw(Key, "Shared", 2));
            AssertBytes(off, Del(Key, "Shared"));
            Assert.AreEqual(PolicyState.Disabled, PolicyStateReader.Read(P(name), off).State, name);

            PolicyStateWriter.Apply(P(name), off, PolicyEdit.NotConfigured);
            Assert.IsTrue(off.IsEmpty, name);
        }
    }

    [TestMethod]
    public void DeclaredValues_KeepTheirComparison_WithAnElementAtTheSameName()
    {
        // Item 3.
        Assert.AreEqual(PolicyState.Enabled, Read("DeclaredChoice", RecDw(Key, "Shared", 1)).State);
        Assert.AreEqual(PolicyState.Disabled, Read("DeclaredChoice", RecDw(Key, "Shared", 0)).State);
        Assert.AreEqual(PolicyState.NotConfigured, Read("DeclaredChoice", RecDw(Key, "Shared", 2)).State);
        Assert.AreEqual(PolicyState.NotConfigured, Read("DeclaredChoice", Del(Key, "Shared")).State);

        // Item 10: the declared disabled value stays, so the policy reads back as Disabled.
        var off = Saved("DeclaredChoice", PolicyEdit.Disabled, RecDw(Key, "Shared", 1));
        AssertBytes(off, RecDw(Key, "Shared", 0));
        Assert.AreEqual(PolicyState.Disabled, PolicyStateReader.Read(P("DeclaredChoice"), off).State);
    }

    [TestMethod]
    [DataRow("DeclaredChoiceLists", "Shared=0 **del.First", DisplayName = "the value list of the first item")]
    [DataRow("DeclaredBoxLists", "Shared=0 On=1 Off=1", DisplayName = "the false side of a check box")]
    [DataRow("DeclaredBoxOnList", "Shared=0 **del.On", DisplayName = "a true list alone")]
    [DataRow("DeclaredInOtherList", "Shared=0 **del.Other", DisplayName = "a list of another option names the value")]
    public void DeclaredDisabledValue_KeepsOnlyItsOwnName(string name, string expected)
    {
        // Item 10.
        var element = P(name).Elements[0] is BooleanElement ? ElementValue.FromBoolean(true) : ElementValue.FromChoice(0);
        var document = Saved(name, PolicyEdit.Enabled(("E", element)));
        Assert.AreEqual(PolicyState.Enabled, PolicyStateReader.Read(P(name), document).State);

        PolicyStateWriter.Apply(P(name), document, PolicyEdit.Disabled);
        var off = Reload(document);
        CollectionAssert.AreEquivalent(
            expected.Split(' '),
            off.GetRecords(Key).Select(r => r.IsInstruction ? r.ValueName : r.ValueName + "=" + r.Data.Span[0]).ToArray());
        Assert.AreEqual(PolicyState.Disabled, PolicyStateReader.Read(P(name), off).State);
        Assert.IsFalse(PolicyStateWriter.Apply(P(name), off, PolicyEdit.Disabled).Changed, "a second Disabled changes nothing");

        // Not Configured clears the rest. The true list of a check box with both lists stays, as in classic
        // (B/Pol_Bool_TrueFalseLists step 5).
        PolicyStateWriter.Apply(P(name), off, PolicyEdit.NotConfigured);
        CollectionAssert.AreEquivalent(
            name == "DeclaredBoxLists" ? new[] { "On" } : [],
            off.GetRecords(Key).Select(r => r.ValueName).ToArray());
    }

    [TestMethod]
    public void SharedValueName_LinesOfAMultiLineBox_AreEnabledAndShown()
    {
        // Item 4.
        var lines = Saved("SharedLines", PolicyEdit.Enabled(("E", ElementValue.FromLines(@"C:\a.exe", @"C:\b.exe"))));
        var read = PolicyStateReader.Read(P("SharedLines"), lines);
        Assert.AreEqual(PolicyState.Enabled, read.State);
        CollectionAssert.AreEqual(new[] { @"C:\a.exe", @"C:\b.exe" }, ((MultiTextValue)read.Elements["E"]).Lines.ToArray());

        // Data that no element reads says nothing.
        Assert.AreEqual(PolicyState.NotConfigured, Read("SharedNumber", RecSz(Key, "Shared", "long text")).State);
        Assert.AreEqual(PolicyState.NotConfigured, Read("GateAndText", RecSz(Key, "Gate", "long text"), RecSz(Key, "Text", "a")).State);
    }

    [TestMethod]
    public void DisabledList_IsAskedBeforeTheElements()
    {
        // Item 5: the policy value of the list is off, a leftover element does not turn the policy on.
        Assert.AreEqual(PolicyState.Disabled, Read("Source", RecDw(Key, "Use", 0), RecSz(Key, "Server", "s")).State);
        Assert.AreEqual(PolicyState.Enabled, Read("Source", RecDw(Key, "Use", 1), Del(Key, "Server")).State);
        Assert.AreEqual(PolicyState.Enabled, Read("Source", RecSz(Key, "Server", "s")).State);
    }

    [TestMethod]
    public void LoneDeleteOfAnElement_IsDisabled_WhateverListsThePolicyDeclares()
    {
        // Item 6.
        Assert.AreEqual(PolicyState.Disabled, Read("Source", Del(Key, "Server")).State);
        Assert.AreEqual(PolicyState.NotConfigured, Read("Source", Del(Key, "Use")).State);
        Assert.AreEqual(PolicyState.Disabled, Read("Logging", Del(Key, "LogPath")).State);
        Assert.AreEqual(PolicyState.Enabled, Read("Logging", Del(Key, "LogPath"), RecDw(Key, "LogSize", 128)).State);
        Assert.AreEqual(PolicyState.Disabled, Read("Logging", RecDw(Key, "LogDropped", 0)).State);
        Assert.AreEqual(PolicyState.Enabled, Read("Logging", RecDw(Key, "LogDropped", 0), RecDw(Key, "LogConnections", 1)).State);
    }

    [TestMethod]
    public void Logging_DisabledFromEveryState_WritesTheCapturedRecords()
    {
        // Items 5, 8 and 9: the four records that classic wrote for the firewall policy.
        byte[][] captured = [RecDw(Key, "LogDropped", 0), RecDw(Key, "LogConnections", 0), Del(Key, "LogPath"), Del(Key, "LogSize")];
        var edit = PolicyEdit.Enabled(
            ("Dropped", ElementValue.FromBoolean(true)),
            ("Connections", ElementValue.FromBoolean(false)),
            ("Path", ElementValue.FromText("p")),
            ("Size", ElementValue.FromNumber(4096)));

        var fromNothing = Saved("Logging", PolicyEdit.Disabled);
        AssertBytes(fromNothing, captured);
        Assert.AreEqual(PolicyState.Disabled, PolicyStateReader.Read(P("Logging"), fromNothing).State);

        var on = Saved("Logging", edit);
        Assert.AreEqual(PolicyState.Enabled, PolicyStateReader.Read(P("Logging"), on).State);
        PolicyStateWriter.Apply(P("Logging"), on, PolicyEdit.Disabled);
        CollectionAssert.AreEquivalent(
            new[] { "LogDropped", "LogConnections", "**del.LogPath", "**del.LogSize" },
            on.GetRecords(Key).Select(r => r.ValueName).ToArray());
        Assert.AreEqual(PolicyState.Disabled, PolicyStateReader.Read(P("Logging"), on).State);

        PolicyStateWriter.Apply(P("Logging"), on, PolicyEdit.NotConfigured);
        Assert.IsTrue(on.IsEmpty);
    }

    [TestMethod]
    public void ListValueAndDropDownAtOneName_TheDropDownIsSavedLast()
    {
        // Item 9.
        var off = Saved("Timeout", PolicyEdit.Disabled, RecDw(Key, "Timeout", 2));
        AssertBytes(off, Del(Key, "Timeout"));
        Assert.AreEqual(PolicyState.Disabled, PolicyStateReader.Read(P("Timeout"), off).State);
    }

    [TestMethod]
    public void DeleteItem_NeverMatchesAMissingValue()
    {
        // Item 7: Disabled leaves the three records that an Enabled first item leaves too.
        var off = Saved("Channel", PolicyEdit.Disabled);
        AssertBytes(off, Del(Key, "First"), Del(Key, "Second"));
        Assert.AreEqual(PolicyState.Disabled, PolicyStateReader.Read(P("Channel"), off).State);

        var on = Saved("Channel", PolicyEdit.Enabled(("First", ElementValue.FromChoice(0)), ("Second", ElementValue.FromChoice(1))));
        AssertBytes(on, Del(Key, "First"), RecSz(Key, "Second", "stable"));
        var read = PolicyStateReader.Read(P("Channel"), on);
        Assert.AreEqual(PolicyState.Enabled, read.State);
        Assert.AreEqual(new ChoiceValue(1), read.Elements["Second"]);

        // The second box says Enabled, so the first shows the item that was saved and a second save needs no new choice.
        Assert.AreEqual(new ChoiceValue(0), read.Elements["First"]);
    }

    [TestMethod]
    public void Disabled_WritesTheFalseSideOfACheckBox()
    {
        // Item 8. The box keeps its place and the changed policy value goes to the end of the key, as on Enabled.
        AssertBytes(
            Saved("GateAndBox", PolicyEdit.Disabled, RecDw(Key, "Gate", 1), RecDw(Key, "Box", 5)),
            RecDw(Key, "Box", 9),
            RecDw(Key, "Gate", 0));

        var lists = Saved("BoxLists", PolicyEdit.Disabled, RecDw(Key, "BothOn", 1), RecDw(Key, "OnlyOn", 1));
        CollectionAssert.AreEquivalent(
            new[] { "BothOn", "**del.Gate", "**del.Both", "BothOff", "**del.OnOnly", "**del.OnlyOn" },
            lists.GetRecords(Key).Select(r => r.ValueName).ToArray());

        // An unchecked box of an Enabled policy writes the same side.
        var unticked = Saved(
            "BoxLists",
            PolicyEdit.Enabled(("Both", ElementValue.FromBoolean(false)), ("OnOnly", ElementValue.FromBoolean(false))),
            RecDw(Key, "BothOn", 1),
            RecDw(Key, "OnlyOn", 1));
        CollectionAssert.AreEquivalent(
            new[] { "BothOn", "Gate", "**del.Both", "BothOff", "**del.OnOnly", "**del.OnlyOn" },
            unticked.GetRecords(Key).Select(r => r.ValueName).ToArray());
    }

    [TestMethod]
    public void EnabledItemsOfAPolicyWithAValueName_LeaveWithItsState()
    {
        // Item 11.
        byte[][] on = [RecDw(Key, "Gate", 1), RecDw(ItemKey, "One", 1), RecSz(ItemKey, "Two", "on")];
        AssertBytes(Saved("GateAndItems", PolicyEdit.Enabled()), on);
        byte[][] off = [Del(Key, "Gate"), Del(ItemKey, "One"), Del(ItemKey, "Two")];
        AssertBytes(Saved("GateAndItems", PolicyEdit.Disabled, on), off);

        // The policy declares an enabled value, so its lone instruction shows Not Configured (B/Pol_Value_EnabledOnly step 1).
        Assert.AreEqual(PolicyState.NotConfigured, Read("GateAndItems", off).State);
        Assert.IsTrue(Saved("GateAndItems", PolicyEdit.NotConfigured, on).IsEmpty);
    }

    [TestMethod]
    public void EveryState_AppliedTwice_ChangesNothingTheSecondTime()
    {
        var edits = new Dictionary<string, PolicyEdit>
        {
            ["SharedNumber"] = PolicyEdit.Enabled(("E", ElementValue.FromNumber(7))),
            ["SharedChoice"] = PolicyEdit.Enabled(("E", ElementValue.FromChoice(2))),
            ["SharedChannel"] = PolicyEdit.Enabled(("E", ElementValue.FromChoice(0))),
            ["DeclaredChoice"] = PolicyEdit.Enabled(("E", ElementValue.FromChoice(1))),
            ["DeclaredChoiceLists"] = PolicyEdit.Enabled(("E", ElementValue.FromChoice(0))),
            ["DeclaredBoxLists"] = PolicyEdit.Enabled(("E", ElementValue.FromBoolean(true))),
            ["Timeout"] = PolicyEdit.Enabled(("E", ElementValue.FromChoice(1))),
            ["Channel"] = PolicyEdit.Enabled(("First", ElementValue.FromChoice(1)), ("Second", ElementValue.FromChoice(1))),
        };
        foreach (var (name, enabled) in edits)
        {
            foreach (var edit in new[] { enabled, PolicyEdit.Disabled, PolicyEdit.NotConfigured })
            {
                // Item 12: another value behind the ones of the policy, so a value that is written twice would move.
                var document = Reload(Parse(Saved(name, edit).ToBytes()[HeaderSize..], RecDw(Key, "Foreign", 3)));
                Assert.IsFalse(PolicyStateWriter.Apply(P(name), document, edit).Changed, name + " " + edit.State);
                Assert.IsFalse(document.HasChanges, name + " " + edit.State);
            }
        }
    }
}
