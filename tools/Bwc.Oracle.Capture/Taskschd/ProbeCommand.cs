using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json.Nodes;

namespace Bwc.Oracle.Capture.Taskschd;

/// Asks the Task Scheduler of this computer what it accepts and what it changes, with tasks of its own
/// (docs/failure-modes/oracle-taskschd.md, section 2).
internal static class ProbeCommand
{
    private const string CustomTrigger = "<WnfStateChangeTrigger><Enabled>true</Enabled><StateName>7508BCA3380C960C</StateName><Data>01</Data><DataOffset>0</DataOffset></WnfStateChangeTrigger>";
    private const string ComHandler = "<ComHandler><ClassId>{00000000-0000-0000-0000-000000000001}</ClassId><Data><![CDATA[probe <data>]]></Data></ComHandler>";
    private const string OldEmail = "<SendEmail><Server>mail.invalid</Server><Subject>s</Subject><To>a@mail.invalid</To><From>b@mail.invalid</From><HeaderFields /></SendEmail>";
    private const string OldMessage = "<ShowMessage><Title>t</Title><Body>b</Body></ShowMessage>";
    private const string EventQuery = "&lt;QueryList&gt;&lt;Query Id=\"0\" Path=\"Application\"&gt;&lt;Select Path=\"Application\"&gt;*[System[Provider[@Name='BwcOracle'] and EventID=1]]&lt;/Select&gt;&lt;/Query&gt;&lt;/QueryList&gt;";

    internal static int Run(RepoPaths repo)
    {
        bool elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
        using OwnedTaskFolder folder = OwnedTaskFolder.Create(Console.WriteLine);
        Console.WriteLine($"probe folder {folder.Path}, administrator rights: {elevated}");
        var report = new ProbeReport(folder.RunId);

        Folders(folder, report);
        Triggers(folder, report);
        Principals(folder, report);
        Settings(folder, report);
        Definitions(folder, report);
        Updates(folder, report);
        Names(folder, report);
        Running(folder, report);
        Defaults(folder, report);
        Texts(folder, report);
        OtherConnections(folder, report);

        string suffix = elevated ? "-elevated" : "";
        var header = new JsonObject
        {
            ["windowsBuild"] = Environment.OSVersion.Version.ToString(),
            ["interfaceVersion"] = $"0x{(uint)folder.Service.HighestVersion:X8}",
            ["administratorRights"] = elevated,
            ["utcOffset"] = TimeZoneInfo.Local.GetUtcOffset(new DateTime(2099, 1, 1)).ToString(),
        };
        string tracked = Path.Combine(repo.OracleDocs, "taskschd", $"api-behavior{suffix}.json");
        report.Write(tracked, Path.Combine(repo.Root, "artifacts", "oracle", "taskschd", $"probe-messages{suffix}.json"), header);
        Console.WriteLine($"{report.Count} cases, wrote {tracked}");
        return 0;
    }

    private static string Me => WindowsIdentity.GetCurrent().User!.Value;

    private static void Folders(OwnedTaskFolder folder, ProbeReport report)
    {
        report.Case("FOLDER-1", "create a folder in a folder", () => { folder.CreateFolder("a"); folder.CreateFolder(@"a\b"); return null; });
        report.Case("FOLDER-2", "create a folder that exists", () => { folder.CreateFolder("a"); return null; });
        report.Case("FOLDER-3", "create a folder whose name differs only in case", () => { folder.CreateFolder("A"); return null; });
        report.Case("FOLDER-4", "delete a folder that holds a folder", () => { folder.DeleteFolder("a"); return null; });
        report.Case("FOLDER-5", "create two levels in one call", () => { folder.CreateFolder(@"deep\er"); return null; });
        report.Case("FOLDER-6", "register a task into a folder that does not exist", () => { folder.RegisterXml(@"new\t", TaskXml.Build(), OwnedTaskFolder.LogonInteractive); return null; });
        report.Case("FOLDER-7", "delete a folder that holds a task", () =>
        {
            folder.CreateFolder("full");
            folder.RegisterXml(@"full\t", TaskXml.Build(), OwnedTaskFolder.LogonInteractive);
            folder.DeleteFolder("full");
            return null;
        });
        report.Case("FOLDER-8", "a folder and a task with the same name", () =>
        {
            folder.CreateFolder("same");
            folder.RegisterXml("same", TaskXml.Build(), OwnedTaskFolder.LogonInteractive);
            return null;
        });
        report.Case("FOLDER-9", "delete a folder that does not exist", () => { folder.DeleteFolder("nothing"); return null; });
    }

    private static void Triggers(OwnedTaskFolder folder, ProbeReport report)
    {
        string me = $"<UserId>{Me}</UserId>";
        (string Id, string Xml)[] triggers =
        [
            ("time", $"<TimeTrigger><StartBoundary>{TaskXml.FarStart}</StartBoundary></TimeTrigger>"),
            ("time-utc", "<TimeTrigger><StartBoundary>2099-01-01T08:00:00Z</StartBoundary></TimeTrigger>"),
            ("time-offset", "<TimeTrigger><StartBoundary>2099-01-01T08:00:00+05:30</StartBoundary></TimeTrigger>"),
            ("time-fraction", "<TimeTrigger><StartBoundary>2099-01-01T08:00:00.1234567</StartBoundary></TimeTrigger>"),
            ("time-no-start", "<TimeTrigger />"),
            ("daily", TaskXml.Calendar("<ScheduleByDay><DaysInterval>3</DaysInterval></ScheduleByDay>")),
            ("weekly", TaskXml.Calendar("<ScheduleByWeek><WeeksInterval>2</WeeksInterval><DaysOfWeek><Monday /><Friday /></DaysOfWeek></ScheduleByWeek>")),
            ("weekly-no-day", TaskXml.Calendar("<ScheduleByWeek><WeeksInterval>1</WeeksInterval><DaysOfWeek /></ScheduleByWeek>")),
            ("monthly", TaskXml.Calendar("<ScheduleByMonth><DaysOfMonth><Day>1</Day><Day>31</Day><Day>Last</Day></DaysOfMonth><Months><January /><June /></Months></ScheduleByMonth>")),
            ("monthly-february-30", TaskXml.Calendar("<ScheduleByMonth><DaysOfMonth><Day>30</Day></DaysOfMonth><Months><February /></Months></ScheduleByMonth>")),
            ("monthly-dow", TaskXml.Calendar("<ScheduleByMonthDayOfWeek><Weeks><Week>1</Week><Week>Last</Week></Weeks><DaysOfWeek><Tuesday /></DaysOfWeek><Months><March /></Months></ScheduleByMonthDayOfWeek>")),
            ("idle", "<IdleTrigger />"),
            ("registration", "<RegistrationTrigger><Delay>PT1M</Delay></RegistrationTrigger>"),
            ("boot", "<BootTrigger><Delay>PT1M</Delay></BootTrigger>"),
            ("logon-any", "<LogonTrigger />"),
            ("logon-me", $"<LogonTrigger>{me}</LogonTrigger>"),
            ("logon-system", "<LogonTrigger><UserId>S-1-5-18</UserId></LogonTrigger>"),
            ("event", $"<EventTrigger><Subscription>{EventQuery}</Subscription></EventTrigger>"),
            ("event-values", $"<EventTrigger><Subscription>{EventQuery}</Subscription><Delay>PT2M</Delay><ValueQueries><Value name=\"id\">Event/System/EventID</Value></ValueQueries></EventTrigger>"),
            ("event-bad-query", "<EventTrigger><Subscription>not a query</Subscription></EventTrigger>"),
            .. from change in new[] { "ConsoleConnect", "ConsoleDisconnect", "RemoteConnect", "RemoteDisconnect", "SessionLock", "SessionUnlock" }
               from who in new[] { "any", "me" }
               select ($"session-{change}-{who}", $"<SessionStateChangeTrigger><StateChange>{change}</StateChange>{(who == "me" ? me : "")}</SessionStateChangeTrigger>"),
        ];
        foreach (var (id, xml) in triggers)
        {
            report.Case("TRIGGER-" + id, "register a task with this trigger and read it back", () =>
            {
                string name = "trigger-" + id;
                dynamic task = folder.RegisterXml(name, TaskXml.Build(xml), OwnedTaskFolder.LogonInteractive);
                return new JsonObject
                {
                    ["type"] = (int)task.Definition.Triggers.Item(1).Type,
                    ["stored"] = TaskXml.Part((string)task.Xml, "Triggers"),
                };
            });
        }

        // The internal triggers of Windows need a newer definition version than the default of a new task.
        foreach (string version in new[] { "1.2", "1.3", "1.4" })
        {
            report.Case("TRIGGER-custom-" + version, "register a task with an internal trigger of Windows at this definition version", () =>
            {
                dynamic task = folder.RegisterXml("custom-" + version, TaskXml.Build(CustomTrigger, version: version), OwnedTaskFolder.LogonInteractive);
                return new JsonObject { ["type"] = (int)task.Definition.Triggers.Item(1).Type, ["stored"] = TaskXml.Part((string)task.Xml, "Triggers") };
            });
        }

        (string Id, string Inner)[] advanced =
        [
            ("repeat", "<Repetition><Interval>PT5M</Interval><Duration>P1D</Duration><StopAtDurationEnd>true</StopAtDurationEnd></Repetition>"),
            ("repeat-hours", "<Repetition><Interval>PT60M</Interval><Duration>PT24H</Duration></Repetition>"),
            ("repeat-forever", "<Repetition><Interval>PT1M</Interval></Repetition>"),
            ("repeat-too-short", "<Repetition><Interval>PT30S</Interval></Repetition>"),
            ("repeat-too-long", "<Repetition><Interval>P32D</Interval></Repetition>"),
            ("repeat-longer-than-duration", "<Repetition><Interval>PT2H</Interval><Duration>PT1H</Duration></Repetition>"),
            ("limit", "<ExecutionTimeLimit>PT30M</ExecutionTimeLimit>"),
            ("end-before-start", "<EndBoundary>2098-01-01T08:00:00</EndBoundary>"),
            ("end", "<EndBoundary>2099-02-01T08:00:00</EndBoundary>"),
            ("disabled", "<Enabled>false</Enabled>"),
        ];
        foreach (var (id, inner) in advanced)
        {
            report.Case("ADVANCED-" + id, "register a one-time trigger with this advanced setting", () =>
            {
                string start = $"<StartBoundary>{TaskXml.FarStart}</StartBoundary>";
                string body = id switch
                {
                    "end" or "end-before-start" or "disabled" => start + inner,
                    _ => inner + start,
                };
                dynamic task = folder.RegisterXml("advanced-" + id, TaskXml.Build($"<TimeTrigger>{body}</TimeTrigger>"), OwnedTaskFolder.LogonInteractive);
                return TaskXml.Part((string)task.Xml, "Triggers");
            });
        }
        report.Case("ADVANCED-random-delay", "register a one-time trigger with a random delay", () =>
            TaskXml.Part((string)folder.RegisterXml("advanced-random", TaskXml.Build($"<TimeTrigger><StartBoundary>{TaskXml.FarStart}</StartBoundary><RandomDelay>PT30M</RandomDelay></TimeTrigger>"), OwnedTaskFolder.LogonInteractive).Xml, "Triggers"));
        report.Case("TRIGGER-count-48", "register 48 triggers", () => (int)folder.RegisterXml("count-48", TaskXml.Build(Repeat(48)), OwnedTaskFolder.LogonInteractive).Definition.Triggers.Count);
        report.Case("TRIGGER-count-49", "register 49 triggers", () => (int)folder.RegisterXml("count-49", TaskXml.Build(Repeat(49)), OwnedTaskFolder.LogonInteractive).Definition.Triggers.Count);

        static string Repeat(int count) => string.Concat(Enumerable.Repeat($"<TimeTrigger><StartBoundary>{TaskXml.FarStart}</StartBoundary></TimeTrigger>", count));
    }

    private static void Principals(OwnedTaskFolder folder, ProbeReport report)
    {
        (string Id, string Principal, int Logon, string? User)[] cases =
        [
            ("interactive", "<LogonType>InteractiveToken</LogonType>", OwnedTaskFolder.LogonInteractive, null),
            ("interactive-highest", "<LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel>", OwnedTaskFolder.LogonInteractive, null),
            ("s4u", "<LogonType>S4U</LogonType>", OwnedTaskFolder.LogonS4U, Me),
            ("s4u-highest", "<LogonType>S4U</LogonType><RunLevel>HighestAvailable</RunLevel>", OwnedTaskFolder.LogonS4U, Me),
            ("password-without-password", "<LogonType>Password</LogonType>", OwnedTaskFolder.LogonPassword, Me),
            ("group-users", "<GroupId>S-1-5-32-545</GroupId>", OwnedTaskFolder.LogonGroup, "S-1-5-32-545"),
            ("group-administrators", "<GroupId>S-1-5-32-544</GroupId>", OwnedTaskFolder.LogonGroup, "S-1-5-32-544"),
            ("local-service", "<UserId>S-1-5-19</UserId>", OwnedTaskFolder.LogonService, "S-1-5-19"),
            ("system", "<UserId>S-1-5-18</UserId>", OwnedTaskFolder.LogonService, "S-1-5-18"),
            ("unknown-account", "<UserId>bwc-no-such-account</UserId><LogonType>InteractiveToken</LogonType>", OwnedTaskFolder.LogonInteractive, "bwc-no-such-account"),
            ("from-xml", $"<UserId>{Me}</UserId><LogonType>InteractiveToken</LogonType>", OwnedTaskFolder.LogonNone, null),
        ];
        foreach (var (id, principal, logon, user) in cases)
        {
            report.Case("PRINCIPAL-" + id, "register a task that runs as this account", () =>
            {
                string name = "principal-" + id;
                dynamic task = folder.RegisterXml(name, TaskXml.Build(principal: principal), logon, user);
                dynamic stored = task.Definition.Principal;
                return new JsonObject
                {
                    ["logonType"] = (int)stored.LogonType,
                    ["runLevel"] = (int)stored.RunLevel,
                    ["stored"] = TaskXml.Part((string)task.Xml, "Principals"),
                    ["update"] = ProbeReport.Try(() => { folder.RegisterDefinition(name, task.Definition, logon, user); return null; }),
                };
            });
        }
    }

    private static void Settings(OwnedTaskFolder folder, ProbeReport report)
    {
        (string Id, string Xml, string Version)[] cases =
        [
            ("none", "", "1.2"),
            ("policy-parallel", "<MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>", "1.2"),
            ("policy-stop", "<MultipleInstancesPolicy>StopExisting</MultipleInstancesPolicy>", "1.2"),
            ("batteries", "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>", "1.2"),
            ("limit-none", "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>", "1.2"),
            ("limit-hours", "<ExecutionTimeLimit>PT72H</ExecutionTimeLimit>", "1.2"),
            ("limit-days", "<ExecutionTimeLimit>P3D</ExecutionTimeLimit>", "1.2"),
            ("restart", "<RestartOnFailure><Interval>PT1M</Interval><Count>3</Count></RestartOnFailure>", "1.2"),
            ("restart-short", "<RestartOnFailure><Interval>PT30S</Interval><Count>3</Count></RestartOnFailure>", "1.2"),
            ("restart-zero", "<RestartOnFailure><Interval>PT1M</Interval><Count>0</Count></RestartOnFailure>", "1.2"),
            ("delete-expired-without-end", "<DeleteExpiredTaskAfter>PT0S</DeleteExpiredTaskAfter>", "1.2"),
            ("idle", "<IdleSettings><Duration>PT5M</Duration><WaitTimeout>PT2H</WaitTimeout><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>true</RestartOnIdle></IdleSettings><RunOnlyIfIdle>true</RunOnlyIfIdle>", "1.2"),
            ("network", "<RunOnlyIfNetworkAvailable>true</RunOnlyIfNetworkAvailable>", "1.2"),
            ("network-unknown", "<NetworkSettings><Name>bwc</Name><Id>{00000000-0000-0000-0000-000000000001}</Id></NetworkSettings><RunOnlyIfNetworkAvailable>true</RunOnlyIfNetworkAvailable>", "1.2"),
            ("wake", "<WakeToRun>true</WakeToRun>", "1.2"),
            ("priority", "<Priority>4</Priority>", "1.2"),
            ("priority-realtime", "<Priority>0</Priority>", "1.2"),
            ("maintenance", "<MaintenanceSettings><Period>P1D</Period><Deadline>P2D</Deadline><Exclusive>false</Exclusive></MaintenanceSettings>", "1.4"),
            ("volatile", "<Volatile>true</Volatile>", "1.4"),
            ("unified-engine", "<UseUnifiedSchedulingEngine>true</UseUnifiedSchedulingEngine>", "1.3"),
            ("unknown-element", "<BwcUnknown>1</BwcUnknown>", "1.2"),
        ];
        foreach (var (id, xml, version) in cases)
        {
            report.Case("SETTING-" + id, "register a task with this setting", () =>
                TaskXml.Part((string)folder.RegisterXml("setting-" + id, TaskXml.Build(settings: xml, version: version), OwnedTaskFolder.LogonInteractive).Xml, "Settings"));
        }
        report.Case("SETTING-hidden", "is a hidden task listed only on request", () =>
        {
            folder.CreateFolder("hidden");
            folder.RegisterXml(@"hidden\t", TaskXml.Build(settings: "<Hidden>true</Hidden>"), OwnedTaskFolder.LogonInteractive);
            dynamic place = folder.Service.GetFolder(folder.Full("hidden"));
            return new JsonObject { ["listedByDefault"] = (int)place.GetTasks(0).Count, ["listedWithHidden"] = (int)place.GetTasks(1).Count };
        });
        for (int level = 0; level <= 7; level++)
        {
            int value = level;
            report.Case($"COMPATIBILITY-{value}", "register a task with this compatibility level", () =>
            {
                dynamic definition = folder.Service.NewTask(0);
                definition.XmlText = TaskXml.Build();
                definition.Settings.Compatibility = value;
                dynamic task = folder.RegisterDefinition($"compatibility-{value}", definition, OwnedTaskFolder.LogonInteractive);
                return new JsonObject { ["version"] = TaskXml.Root((string)task.Xml).Attribute("version")?.Value, ["readBack"] = (int)task.Definition.Settings.Compatibility };
            });
        }
    }

    private static void Definitions(OwnedTaskFolder folder, ProbeReport report)
    {
        (string Id, string Actions, string Version)[] actions =
        [
            ("exec", "<Exec id=\"one\"><Command>cmd.exe</Command><Arguments>/c exit 0</Arguments><WorkingDirectory>%SystemRoot%</WorkingDirectory></Exec>", "1.2"),
            ("exec-empty", "<Exec><Command></Command></Exec>", "1.2"),
            ("com-handler", ComHandler, "1.2"),
            ("send-email", OldEmail, "1.2"),
            ("show-message", OldMessage, "1.2"),
            ("none", "", "1.2"),
            ("count-32", string.Concat(Enumerable.Repeat(TaskXml.Exit0, 32)), "1.2"),
            ("count-33", string.Concat(Enumerable.Repeat(TaskXml.Exit0, 33)), "1.2"),
        ];
        foreach (var (id, xml, version) in actions)
        {
            report.Case("ACTION-" + id, "register a task with this action", () =>
            {
                dynamic task = folder.RegisterXml("action-" + id, TaskXml.Build(actions: xml, version: version), OwnedTaskFolder.LogonInteractive);
                return id.StartsWith("count", StringComparison.Ordinal) ? (int)task.Definition.Actions.Count : TaskXml.Part((string)task.Xml, "Actions");
            });
        }
        report.Case("XML-malformed", "register text that is not XML", () => { folder.RegisterXml("xml-malformed", "<Task", OwnedTaskFolder.LogonInteractive); return null; });
        report.Case("XML-other-namespace", "register XML of another kind", () => { folder.RegisterXml("xml-other", "<Task xmlns=\"urn:bwc\" />", OwnedTaskFolder.LogonInteractive); return null; });
        report.Case("XML-newer-version", "register a definition of a version that does not exist", () => (string)folder.RegisterXml("xml-newer", TaskXml.Build(version: "1.9"), OwnedTaskFolder.LogonInteractive).Xml);
        report.Case("XML-validate-only", "does the validate flag register anything", () =>
        {
            folder.RegisterXml("validate-only", TaskXml.Build(), OwnedTaskFolder.LogonInteractive, flags: 1);
            return folder.Exists("validate-only");
        });
    }

    private static void Updates(OwnedTaskFolder folder, ProbeReport report)
    {
        string rich = TaskXml.Build(
            CustomTrigger + $"<TimeTrigger id=\"keep\"><StartBoundary>2099-01-01T08:00:00Z</StartBoundary></TimeTrigger><EventTrigger><Subscription>{EventQuery}</Subscription><ValueQueries><Value name=\"id\">Event/System/EventID</Value></ValueQueries></EventTrigger>",
            TaskXml.Exit0 + ComHandler,
            settings: "<MaintenanceSettings><Period>P1D</Period><Deadline>P2D</Deadline></MaintenanceSettings>",
            info: "<Source>probe source</Source><Version>7.1</Version><Description>first</Description><Documentation>probe documentation</Documentation>",
            version: "1.4",
            extra: "<Data>probe data</Data>");

        report.Case("UPDATE-canonical-stable", "is a definition stable after the first load by Windows", () =>
        {
            string once = folder.Canonical(rich);
            return TaskXml.FirstDifference(once, folder.Canonical(once)) ?? "stable";
        });
        report.Case("UPDATE-stored-equals-loaded", "does the stored text equal the loaded definition", () =>
        {
            dynamic task = folder.RegisterXml("update-rich", rich, OwnedTaskFolder.LogonInteractive);
            return new JsonObject
            {
                ["storedAgainstDefinition"] = TaskXml.FirstDifference((string)task.Xml, (string)task.Definition.XmlText) ?? "equal",
                ["storedCanonicalAgainstDefinition"] = TaskXml.FirstDifference(folder.Canonical((string)task.Xml), (string)task.Definition.XmlText) ?? "equal",
            };
        });
        report.Case("UPDATE-one-field", "what else changes when only the description is changed", () =>
        {
            folder.RegisterXml("update-one", rich, OwnedTaskFolder.LogonInteractive);
            dynamic task = folder.Get("update-one");
            string before = folder.Canonical((string)task.Xml);
            dynamic definition = task.Definition;
            definition.RegistrationInfo.Description = "second";
            folder.RegisterDefinition("update-one", definition, OwnedTaskFolder.LogonInteractive);
            string after = folder.Canonical((string)folder.Get("update-one").Xml);
            return new JsonObject
            {
                ["first"] = TaskXml.FirstDifference(before, after),
                ["afterUndo"] = TaskXml.FirstDifference(before, after.Replace(">second<", ">first<", StringComparison.Ordinal)) ?? "nothing else",
            };
        });
        const int UpdateOnly = 4;
        const int ValidateOnly = 1;
        report.Case("UPDATE-text-unchanged", "save the stored text again without a change", () =>
        {
            folder.RegisterXml("text-unchanged", rich, OwnedTaskFolder.LogonInteractive);
            string before = (string)folder.Get("text-unchanged").Xml;
            folder.RegisterXml("text-unchanged", before, OwnedTaskFolder.LogonInteractive, flags: UpdateOnly);
            string after = (string)folder.Get("text-unchanged").Xml;
            return new JsonObject { ["sameText"] = before == after, ["difference"] = TaskXml.FirstDifference(before, after) };
        });
        report.Case("UPDATE-text-one-field", "what else changes when only the description is changed in the stored text", () =>
        {
            folder.RegisterXml("text-one", rich, OwnedTaskFolder.LogonInteractive);
            string before = (string)folder.Get("text-one").Xml;
            string edited = before.Replace("<Description>first</Description>", "<Description>second</Description>", StringComparison.Ordinal);
            folder.RegisterXml("text-one", edited, OwnedTaskFolder.LogonInteractive, flags: UpdateOnly);
            string after = (string)folder.Get("text-one").Xml;
            return new JsonObject { ["againstBefore"] = TaskXml.FirstDifference(before, after), ["againstSent"] = TaskXml.FirstDifference(edited, after) };
        });
        report.Case("UPDATE-text-security", "does a save of the stored text keep the permissions of the task", () =>
        {
            folder.RegisterXml("text-security", rich, OwnedTaskFolder.LogonInteractive);
            folder.SetSecurity("text-security", $"D:(A;;FA;;;BA)(A;;FA;;;SY)(A;;FA;;;{WindowsIdentity.GetCurrent().User!.Value})(A;;FR;;;WD)");
            string set = (string)folder.Get("text-security").GetSecurityDescriptor(7);
            string stored = (string)folder.Get("text-security").Xml;
            folder.RegisterXml("text-security", stored, OwnedTaskFolder.LogonInteractive, flags: UpdateOnly);
            return new JsonObject { ["textHoldsDescriptor"] = stored.Contains("<SecurityDescriptor>", StringComparison.Ordinal), ["kept"] = set == (string)folder.Get("text-security").GetSecurityDescriptor(7) };
        });
        report.Case("UPDATE-text-last-run", "do the last run time and result survive a save", () =>
        {
            folder.RegisterXml("text-last-run", TaskXml.Build(actions: Exit3, enabled: true), OwnedTaskFolder.LogonInteractive);
            folder.Run("text-last-run");
            WaitForResult(folder, "text-last-run", 3);
            DateTime ran = (DateTime)folder.Get("text-last-run").LastRunTime;
            folder.RegisterXml("text-last-run", (string)folder.Get("text-last-run").Xml, OwnedTaskFolder.LogonInteractive, flags: UpdateOnly);
            dynamic after = folder.Get("text-last-run");
            return new JsonObject { ["timeKept"] = ran == (DateTime)after.LastRunTime, ["resultKept"] = (int)after.LastTaskResult == 3 };
        });
        report.Case("UPDATE-validate-good", "check a definition without saving it", () => { folder.RegisterXml("validate-good", rich, OwnedTaskFolder.LogonInteractive, flags: ValidateOnly); return folder.Exists("validate-good"); });
        report.Case("UPDATE-validate-bad", "check a wrong definition without saving it", () => { folder.RegisterXml("validate-bad", TaskXml.Build("<TimeTrigger/>"), OwnedTaskFolder.LogonInteractive, flags: ValidateOnly); return folder.Exists("validate-bad"); });
        report.Case("UPDATE-registration-fires", "does a save run a task with a registration trigger", () =>
        {
            folder.RegisterXml("fires", TaskXml.Build("<RegistrationTrigger/>", actions: Exit3), OwnedTaskFolder.LogonInteractive);
            string enabled = ((string)folder.Get("fires").Xml).Replace("<Enabled>false</Enabled>", "<Enabled>true</Enabled>", StringComparison.Ordinal);
            folder.RegisterXml("fires", enabled, OwnedTaskFolder.LogonInteractive, flags: UpdateOnly);
            WaitForResult(folder, "fires", 3);
            return (int)folder.Get("fires").LastTaskResult == 3;
        });
        report.Case("UPDATE-lower-version", "set an older compatibility level on a task that uses newer parts", () =>
        {
            const int Vista = 2;
            folder.RegisterXml("update-lower", rich, OwnedTaskFolder.LogonInteractive);
            dynamic definition = folder.Get("update-lower").Definition;
            definition.Settings.Compatibility = Vista;
            string changed = (string)definition.XmlText;
            folder.RegisterDefinition("update-lower", definition, OwnedTaskFolder.LogonInteractive);
            return TaskXml.FirstDifference(changed, folder.Canonical((string)folder.Get("update-lower").Xml)) ?? "nothing lost";
        });
        report.Case("UPDATE-security", "does an update without a descriptor keep the permissions of the task", () =>
        {
            const int OwnerGroupDacl = 7;
            folder.RegisterXml("update-security", TaskXml.Build(), OwnedTaskFolder.LogonInteractive);
            string start = (string)folder.Get("update-security").GetSecurityDescriptor(OwnerGroupDacl);
            folder.SetSecurity("update-security", $"D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;FA;;;{Me})(A;;FR;;;WD)");
            string set = (string)folder.Get("update-security").GetSecurityDescriptor(OwnerGroupDacl);
            folder.RegisterDefinition("update-security", folder.Get("update-security").Definition, OwnedTaskFolder.LogonInteractive);
            string after = (string)folder.Get("update-security").GetSecurityDescriptor(OwnerGroupDacl);
            return new JsonObject { ["new"] = start, ["set"] = set, ["afterUpdate"] = after, ["kept"] = set == after };
        });
        report.Case("UPDATE-enabled", "is the enabled state part of the definition", () =>
        {
            folder.RegisterXml("update-enabled", TaskXml.Build(enabled: true), OwnedTaskFolder.LogonInteractive);
            folder.SetEnabled("update-enabled", false);
            dynamic task = folder.Get("update-enabled");
            var result = new JsonObject
            {
                ["xmlAfterDisable"] = TaskXml.Value((string)task.Xml, "Settings", "Enabled") ?? "absent",
                ["definitionAfterDisable"] = (bool)task.Definition.Settings.Enabled,
                ["stateAfterDisable"] = (int)task.State,
            };
            folder.RegisterDefinition("update-enabled", task.Definition, OwnedTaskFolder.LogonInteractive);
            result["enabledAfterUpdate"] = (bool)folder.Get("update-enabled").Enabled;
            return result;
        });
        report.Case("UPDATE-create-only", "register over a task that exists with the create flag", () =>
        {
            const int CreateOnly = 2;
            folder.RegisterXml("update-create", TaskXml.Build(), OwnedTaskFolder.LogonInteractive);
            folder.RegisterXml("update-create", TaskXml.Build(), OwnedTaskFolder.LogonInteractive, flags: CreateOnly);
            return null;
        });
        report.Case("UPDATE-update-only", "register with the update flag when the task is gone", () =>
        {
            const int UpdateOnly = 4;
            folder.RegisterXml("update-gone", TaskXml.Build(), OwnedTaskFolder.LogonInteractive, flags: UpdateOnly);
            return null;
        });
        report.Case("UPDATE-uri", "does Windows write the path into the definition", () => TaskXml.Value((string)folder.RegisterXml("update-uri", TaskXml.Build(info: @"<URI>\Other\Name</URI>"), OwnedTaskFolder.LogonInteractive).Xml, "RegistrationInfo", "URI"));
        report.Case("UPDATE-running", "is a running task ended by an update", () =>
        {
            folder.RegisterXml("update-running", TaskXml.Build(actions: Wait, enabled: true), OwnedTaskFolder.LogonInteractive);
            folder.Run("update-running");
            WaitForState(folder, "update-running", 4);
            folder.RegisterDefinition("update-running", folder.Get("update-running").Definition, OwnedTaskFolder.LogonInteractive);
            int state = (int)folder.Get("update-running").State;
            folder.Stop("update-running");
            return new JsonObject { ["stateAfterUpdate"] = state };
        });
    }

    private const string Wait = "<Exec><Command>%SystemRoot%\\System32\\cmd.exe</Command><Arguments>/c %SystemRoot%\\System32\\ping.exe -n 30 127.0.0.1 &gt;nul</Arguments></Exec>";

    private static void Names(OwnedTaskFolder folder, ProbeReport report)
    {
        (string Id, string Name)[] names =
        [
            ("space-end", "name "), ("dot-end", "name."), ("dot-only", "..."), ("slash", "a/b"), ("colon", "a:b"), ("star", "a*b"), ("question", "a?b"),
            ("quote", "a\"b"), ("less", "a<b"), ("pipe", "a|b"), ("tab", "a\tb"), ("device", "con"), ("unicode", "Zeit für Ää 時"), ("percent", "%TEMP%"),
            ("long-190", new string('n', 190)), ("long-255", new string('n', 255)),
        ];
        foreach (var (id, name) in names)
        {
            report.Case("NAME-" + id, "register a task with this name", () =>
            {
                string stored = (string)folder.RegisterXml(name, TaskXml.Build(), OwnedTaskFolder.LogonInteractive).Name;
                return new JsonObject { ["sameName"] = stored == name, ["length"] = stored.Length };
            });
        }
        report.Case("NAME-case", "is the name of a task case sensitive", () =>
        {
            folder.RegisterXml("Case", TaskXml.Build(info: "<Description>one</Description>"), OwnedTaskFolder.LogonInteractive);
            folder.RegisterXml("cASE", TaskXml.Build(info: "<Description>two</Description>"), OwnedTaskFolder.LogonInteractive);
            dynamic task = folder.Get("Case");
            return new JsonObject { ["storedName"] = (string)task.Name, ["description"] = (string)task.Definition.RegistrationInfo.Description };
        });
    }

    private static readonly string Exit3 = TaskXml.Exit0.Replace("exit 0", "exit 3", StringComparison.Ordinal);

    private static void WaitForResult(OwnedTaskFolder folder, string name, int result)
    {
        var watch = Stopwatch.StartNew();
        while ((int)folder.Get(name).LastTaskResult != result && watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            Thread.Sleep(50);
        }
    }

    private static void WaitForState(OwnedTaskFolder folder, string name, int state)
    {
        var watch = Stopwatch.StartNew();
        while ((int)folder.Get(name).State != state)
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(10))
            {
                throw new TimeoutException($"the task did not reach state {state}");
            }
            Thread.Sleep(50);
        }
    }

    private static void Running(OwnedTaskFolder folder, ProbeReport report)
    {
        report.Case("RUN-exit-code", "run a task and read its result", () =>
        {
            folder.RegisterXml("run-exit", TaskXml.Build(actions: Exit3, enabled: true), OwnedTaskFolder.LogonInteractive);
            int before = (int)folder.Get("run-exit").LastTaskResult;
            folder.Run("run-exit");
            WaitForResult(folder, "run-exit", 3);
            dynamic task = folder.Get("run-exit");
            return new JsonObject { ["resultBeforeFirstRun"] = $"0x{before:X8}", ["result"] = (int)task.LastTaskResult, ["state"] = (int)task.State };
        });
        report.Case("RUN-stop", "end a running task", () =>
        {
            folder.RegisterXml("run-stop", TaskXml.Build(actions: Wait, enabled: true), OwnedTaskFolder.LogonInteractive);
            folder.Run("run-stop");
            WaitForState(folder, "run-stop", 4);
            dynamic instance = folder.Get("run-stop").GetInstances(0).Item(1);
            var result = new JsonObject
            {
                ["instances"] = (int)folder.Get("run-stop").GetInstances(0).Count,
                ["currentAction"] = (string)instance.CurrentAction,
                ["runningWhileListed"] = (int)instance.State,
                ["resultWhileRunning"] = $"0x{(int)folder.Get("run-stop").LastTaskResult:X8}",
            };
            folder.Stop("run-stop");
            WaitForState(folder, "run-stop", 3);
            result["resultAfterEnd"] = $"0x{(int)folder.Get("run-stop").LastTaskResult:X8}";
            return result;
        });
        report.Case("RUN-again", "run a task that runs already and starts no second instance", () =>
        {
            folder.RegisterXml("run-again", TaskXml.Build(actions: Wait, enabled: true), OwnedTaskFolder.LogonInteractive);
            folder.Run("run-again");
            WaitForState(folder, "run-again", 4);
            JsonNode second = ProbeReport.Try(() => { folder.Run("run-again"); return null; });
            Thread.Sleep(500);
            int instances = (int)folder.Get("run-again").GetInstances(0).Count;
            folder.Stop("run-again");
            return new JsonObject { ["second"] = second, ["instances"] = instances };
        });
        report.Case("RUN-disabled", "run a disabled task", () => { folder.RegisterXml("run-disabled", TaskXml.Build(), OwnedTaskFolder.LogonInteractive); folder.Run("run-disabled"); return null; });
        report.Case("RUN-not-on-demand", "run a task that does not allow it", () =>
        {
            folder.RegisterXml("run-demand", TaskXml.Build(settings: "<AllowStartOnDemand>false</AllowStartOnDemand>", enabled: true), OwnedTaskFolder.LogonInteractive);
            folder.Run("run-demand");
            return null;
        });
        report.Case("RUN-stop-idle", "end a task that does not run", () => { folder.RegisterXml("run-idle", TaskXml.Build(enabled: true), OwnedTaskFolder.LogonInteractive); folder.Stop("run-idle"); return null; });
        report.Case("RUN-missing-program", "run a task whose program does not exist", () =>
        {
            folder.RegisterXml("run-missing", TaskXml.Build(actions: "<Exec><Command>%SystemRoot%\\bwc-no-such-program.exe</Command></Exec>", enabled: true), OwnedTaskFolder.LogonInteractive);
            folder.Run("run-missing");
            Thread.Sleep(1500);
            return new JsonObject { ["result"] = $"0x{(int)folder.Get("run-missing").LastTaskResult:X8}", ["state"] = (int)folder.Get("run-missing").State };
        });
        report.Case("RUN-times-local", "are the times of the interface local times", () =>
        {
            dynamic task = folder.RegisterXml("run-times-local", TaskXml.Build($"<TimeTrigger><StartBoundary>{TaskXml.FarStart}</StartBoundary></TimeTrigger>", enabled: true), OwnedTaskFolder.LogonInteractive);
            return new JsonObject { ["start"] = TaskXml.FarStart, ["next"] = ((DateTime)task.NextRunTime).ToString("s") };
        });
        report.Case("RUN-times", "what are the times of a task that never ran and never will", () =>
        {
            dynamic task = folder.RegisterXml("run-times", TaskXml.Build(), OwnedTaskFolder.LogonInteractive);
            return new JsonObject { ["last"] = ((DateTime)task.LastRunTime).ToString("s"), ["next"] = ((DateTime)task.NextRunTime).ToString("s"), ["missed"] = (int)task.NumberOfMissedRuns };
        });
        report.Case("RUN-delete-running", "delete a task while it runs", () =>
        {
            folder.RegisterXml("run-delete", TaskXml.Build(actions: Wait, enabled: true), OwnedTaskFolder.LogonInteractive);
            folder.Run("run-delete");
            WaitForState(folder, "run-delete", 4);
            folder.Delete("run-delete");
            return new JsonObject { ["exists"] = folder.Exists("run-delete") };
        });
    }

    private static void Texts(OwnedTaskFolder folder, ProbeReport report)
    {
        report.Case("TEXT-order", "does the order of the elements of a trigger matter", () =>
        {
            string trigger = $"<CalendarTrigger><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay><Enabled>false</Enabled><RandomDelay>PT1M</RandomDelay><ExecutionTimeLimit>PT1H</ExecutionTimeLimit><EndBoundary>2099-02-01T08:00:00</EndBoundary><StartBoundary>{TaskXml.FarStart}</StartBoundary><Repetition><Duration>PT1H</Duration><Interval>PT5M</Interval></Repetition></CalendarTrigger>";
            return TaskXml.Part((string)folder.RegisterXml("text-order", TaskXml.Build(trigger), OwnedTaskFolder.LogonInteractive).Xml, "Triggers");
        });
        report.Case("TEXT-special", "special characters, line breaks and characters outside the basic plane in a description", () =>
        {
            const string Text = "a & b < c > \"d\" 'e' \u00E4 \u6642 \U0001F600\r\nsecond line\ttab ";
            string info = $"<Description>{System.Security.SecurityElement.Escape(Text)}</Description>";
            string stored = (string)folder.RegisterXml("text-special", TaskXml.Build(info: info), OwnedTaskFolder.LogonInteractive).Definition.RegistrationInfo.Description;
            return new JsonObject { ["same"] = stored == Text, ["sameWithoutCarriageReturn"] = stored == Text.Replace("\r", "", StringComparison.Ordinal), ["sameTrimmedWithLineFeeds"] = stored == Text.Replace("\r\n", "\n", StringComparison.Ordinal).Trim(), ["length"] = stored.Length, ["sent"] = Text.Length };
        });
        report.Case("TEXT-special-property", "the same description set through the definition object", () =>
        {
            const string Text = " a & b\r\nsecond line ";
            folder.RegisterXml("text-property", TaskXml.Build(), OwnedTaskFolder.LogonInteractive);
            dynamic definition = folder.Get("text-property").Definition;
            definition.RegistrationInfo.Description = Text;
            folder.RegisterDefinition("text-property", definition, OwnedTaskFolder.LogonInteractive);
            string stored = (string)folder.Get("text-property").Definition.RegistrationInfo.Description;
            return new JsonObject { ["same"] = stored == Text, ["sameWithLineFeeds"] = stored == Text.Replace("\r\n", "\n", StringComparison.Ordinal), ["sameTrimmed"] = stored == Text.Trim(), ["sameTrimmedWithLineFeeds"] = stored == Text.Replace("\r\n", "\n", StringComparison.Ordinal).Trim() };
        });
        report.Case("TEXT-declaration", "text with a UTF-16 declaration", () => { folder.RegisterXml("text-declaration", "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" + TaskXml.Build(), OwnedTaskFolder.LogonInteractive); return null; });
        report.Case("TEXT-declaration-utf8", "text with a UTF-8 declaration", () => { folder.RegisterXml("text-declaration-8", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n" + TaskXml.Build(), OwnedTaskFolder.LogonInteractive); return null; });
        report.Case("TEXT-comment", "is an XML comment kept", () => ((string)folder.RegisterXml("text-comment", TaskXml.Build(info: "<!-- note -->"), OwnedTaskFolder.LogonInteractive).Xml).Contains("note", StringComparison.Ordinal));
        foreach (var (id, limit) in new[] { ("month", "P1M"), ("year", "P1Y"), ("mixed", "P1DT2H3M4S"), ("weeks", "P2W"), ("negative", "-PT1H"), ("fraction", "PT1.5S"), ("minutes-90", "PT90M") })
        {
            report.Case("DURATION-" + id, "a run time limit in this form", () =>
                TaskXml.Value((string)folder.RegisterXml("duration-" + id, TaskXml.Build(settings: $"<ExecutionTimeLimit>{limit}</ExecutionTimeLimit>"), OwnedTaskFolder.LogonInteractive).Xml, "Settings", "ExecutionTimeLimit"));
        }
        foreach (var (id, start) in new[] { ("past", "1990-01-01T00:00:00"), ("date-only", "2099-01-01"), ("no-seconds", "2099-01-01T08:00"), ("minus-zero", "2099-01-01T08:00:00-00:00"), ("spring-gap", "2099-03-08T02:30:00"), ("year-1600", "1600-01-01T00:00:00") })
        {
            report.Case("START-" + id, "a start time in this form", () =>
                TaskXml.Value((string)folder.RegisterXml("start-" + id, TaskXml.Build($"<TimeTrigger><StartBoundary>{start}</StartBoundary></TimeTrigger>"), OwnedTaskFolder.LogonInteractive).Xml, "Triggers", "TimeTrigger", "StartBoundary"));
        }
        report.Case("RUNNING-list", "does the list of all running tasks hold a task of the user", () =>
        {
            folder.RegisterXml("running-list", TaskXml.Build(actions: Wait, enabled: true), OwnedTaskFolder.LogonInteractive);
            folder.Run("running-list");
            WaitForState(folder, "running-list", 4);
            bool found = false;
            foreach (dynamic running in folder.Service.GetRunningTasks(1))
            {
                found |= (string)running.Path == folder.Full("running-list");
            }
            folder.Stop("running-list");
            return found;
        });
        report.Case("READ-all", "how many tasks and folders can not be read", () =>
        {
            int tasks = 0, unreadable = 0;
            void Walk(dynamic place)
            {
                foreach (dynamic task in place.GetTasks(1))
                {
                    tasks++;
                    try { _ = (string)task.Xml; } catch (Exception) { unreadable++; }
                }
                foreach (dynamic child in place.GetFolders(0))
                {
                    Walk(child);
                }
            }
            Walk(folder.Service.GetFolder(@"\"));
            return new JsonObject { ["anyTasks"] = tasks > 0, ["unreadable"] = unreadable };
        });
    }

    private static void OtherConnections(OwnedTaskFolder folder, ProbeReport report)
    {
        folder.RegisterXml("connect", TaskXml.Build(), OwnedTaskFolder.LogonInteractive);
        (string Id, string? Server)[] servers = [("localhost", "localhost"), ("loopback-address", "127.0.0.1"), ("own-name", Environment.MachineName), ("empty", ""), ("unknown", "bwc-no-such-computer.invalid")];
        foreach (var (id, server) in servers)
        {
            report.Case("CONNECT-" + id, "connect to this name and read the folder of the probe", () =>
            {
                dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
                var watch = Stopwatch.StartNew();
                service.Connect(server);
                return new JsonObject
                {
                    ["tasksSeen"] = (int)service.GetFolder(folder.Path).GetTasks(1).Count > 0,
                    ["targetIsOwnName"] = string.Equals((string)service.TargetServer, Environment.MachineName, StringComparison.OrdinalIgnoreCase),
                    ["slowerThanOneSecond"] = watch.Elapsed > TimeSpan.FromSeconds(1),
                };
            });
        }
    }

    private static void Defaults(OwnedTaskFolder folder, ProbeReport report)
    {
        report.Case("DEFAULT-new", "the definition of a new task", () => (string)folder.Service.NewTask(0).XmlText);
        report.Case("DEFAULT-threads", "can one connection be used from another thread", () =>
        {
            int count = 0;
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    count = (int)folder.Service.GetFolder(folder.Path).GetTasks(1).Count;
                }
                catch (Exception error)
                {
                    failure = error;
                }
            });
            thread.Start();
            thread.Join();
            return failure is null ? new JsonObject { ["works"] = true, ["tasksSeen"] = count > 0 } : throw failure;
        });
    }
}
