using System.Text;
using System.Text.Json.Nodes;

namespace Bwc.Oracle.Capture;

// `selftest`: the save, the restore and the interrupt of a regedit capture, on a throwaway key under HKCU\Software\BWC-E2E and a backup
// file of its own. It never reads or writes the real applet key, starts no regedit and needs no GUI mutex.
// Output: regedit-selftest.json, one pass or fail line per case (docs/failure-modes/oracle.md, section 2).
internal static class SessionSelfTest
{
    private const uint Sz = 1;
    private const uint Dword = 4;

    internal static int Run(RepoPaths repo)
    {
        AppletKey key = AppletKey.ForSelftest();
        string backup = Path.Combine(Path.GetDirectoryName(repo.SelftestJson)!, "selftest", "regedit-applet-backup.json");
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        int cleaned = 0;
        AppletSession session = null!;
        var cases = new JsonArray();
        bool allPass = true;

        void Case(string name, Action body)
        {
            string detail = "ok";
            bool pass = true;
            try
            {
                // Each case stands for a new process, so an interrupt of the case before it is over.
                SessionGate.Open();
                session = new AppletSession(key, backup, () => cleaned++);
                File.Delete(backup);
                RegistryGuard.DeleteSelftestKey(key);
                body();
            }
            catch (Exception ex)
            {
                pass = false;
                detail = ex.GetType().Name + ": " + ex.Message;
            }

            Console.WriteLine($"selftest: {(pass ? "PASS" : "FAIL")} {name}{(pass ? string.Empty : " - " + detail)}");
            cases.Add(new JsonObject { ["case"] = name, ["pass"] = pass, ["detail"] = detail });
            allPass &= pass;
        }

        void ExpectRestored(string before)
        {
            Expect(AppletSnapshot.Capture(key).Describe() == before, "the settings are not the ones from before");
            Expect(!File.Exists(backup), "the backup file is still there");
        }

        try
        {
            Case("a normal run restores every change and removes the backup", () =>
            {
                string before = Seed(key);
                bool saved = false;
                cleaned = 0;
                session.Run("selftest", () =>
                {
                    saved = File.Exists(backup);
                    Mutate(key);
                });
                Expect(saved, "there was no backup file while the body ran");
                Expect(cleaned == 2, "the clean step did not run before and after the body");
                ExpectRestored(before);
            });

            Case("a body that throws is restored, and its error reaches the caller", () =>
            {
                string before = Seed(key);
                Exception? error = Catch(() => session.Run("selftest", () =>
                {
                    Mutate(key);
                    throw new InvalidOperationException("boom");
                }));
                Expect(error is InvalidOperationException { Message: "boom" }, $"the caller got {error?.GetType().Name ?? "no error"}");
                ExpectRestored(before);
            });

            Case("a stopped run leaves the backup, the next run refuses, and the cleanup restores", () =>
            {
                string before = Seed(key);
                session.Run("selftest", () => Mutate(key), simulateCrash: true);
                string changed = AppletSnapshot.Capture(key).Describe();
                Expect(changed != before && File.Exists(backup), "the simulated crash left no change or no backup");

                bool ran = false;
                Exception? error = Catch(() => session.Run("selftest", () => ran = true));
                Expect(error is OracleRefusal && !ran, "a second run was not refused");
                Expect(AppletSnapshot.Capture(key).Describe() == changed, "the refused run changed the settings");

                Expect(AppletBackup.Restore(backup, key), "the backup was not used");
                ExpectRestored(before);
                Expect(!AppletBackup.Restore(backup, key), "a second restore found something to do");
            });

            Case("an interrupt restores and refuses every later change of the body", () =>
            {
                string before = Seed(key);
                var order = new List<string>();
                Exception? late = null;
                session.Run("selftest", () =>
                {
                    Mutate(key);
                    IReadOnlyList<string> problems = Task.Run(() => session.Interrupt(() => order.Add("end regedit"))).Result;
                    Expect(problems.Count == 0, string.Join("; ", problems));
                    Expect(order.Count == 1, "regedit was not ended");
                    late = Catch(() => RegistryGuard.SetAppletValue(key, string.Empty, "LastKey", Sz, Text("late")));
                });
                Expect(late is OperationCanceledException, "the body could still write after the interrupt");
                ExpectRestored(before);
            });

            Case("an interrupt before the start stops the capture before it saves or changes anything", () =>
            {
                string before = Seed(key);
                bool ran = false;
                Expect(session.Interrupt(() => { }).Count == 0, "an interrupt with nothing to restore reported a problem");
                Expect(Catch(() => session.Run("selftest", () => ran = true)) is OperationCanceledException && !ran, "the capture still started");
                ExpectRestored(before);
            });

            Case("an interrupt that cannot end regedit keeps the backup for the cleanup", () =>
            {
                string before = Seed(key);
                IReadOnlyList<string> problems = [];
                session.Run("selftest", () =>
                {
                    Mutate(key);
                    cleaned = 0;
                    problems = Task.Run(() => session.Interrupt(() => throw new InvalidOperationException("still open"))).Result;
                });
                Expect(problems.Count == 1 && problems[0] == "still open", "the problem was not reported");
                Expect(cleaned == 1, "the clean step did not run once");
                Expect(File.Exists(backup), "the backup is gone, and the open regedit can still write its settings");

                // The cleanup is a process of its own, with an open gate.
                SessionGate.Open();
                Expect(AppletBackup.Restore(backup, key), "the backup was not used");
                ExpectRestored(before);
            });

            Case("a key that did not exist is removed again", () =>
            {
                session.Run("selftest", () => Mutate(key), simulateCrash: true);
                Expect(AppletSnapshot.Capture(key).Describe() != "applet key absent", "the body wrote nothing");
                Expect(AppletBackup.Restore(backup, key), "the backup was not used");
                ExpectRestored("applet key absent");
            });

            Case("odd names, types and data survive the file", () =>
            {
                Seed(key);
                RegistryGuard.SetAppletValue(key, string.Empty, string.Empty, Sz, Text("default value"));
                RegistryGuard.SetAppletValue(key, "Favorites", "no end", Sz, Encoding.Unicode.GetBytes("no end"));
                RegistryGuard.SetAppletValue(key, "Favorites", "one byte", Sz, [0x41]);
                RegistryGuard.SetAppletValue(key, "Favorites", "unknown type", 0x00012345, [1, 2, 3]);
                RegistryGuard.SetAppletValue(key, "Favorites", "empty", 3, []);
                RegistryGuard.SetAppletValue(key, "Favorites", "half a pair \ud83d", Sz, Text("\ud83d"));
                RegistryGuard.SetAppletValue(key, "Favorites", "\"quotes\" and <tags> \u00e9\u4e2d\n", Sz, Text("x"));
                RegistryGuard.SetAppletValue(key, "Favorites", "large", 3, new byte[100_000]);
                string before = AppletSnapshot.Capture(key).Describe();
                session.Run("selftest", () => RegistryGuard.DeleteAppletSubtree(key, "Favorites"), simulateCrash: true);
                Expect(AppletBackup.Restore(backup, key), "the backup was not used");
                ExpectRestored(before);
            });

            Case("a damaged file and the file of another key change nothing", () =>
            {
                Seed(key);
                session.Run("selftest", () => Mutate(key), simulateCrash: true);
                string changed = AppletSnapshot.Capture(key).Describe();
                string good = File.ReadAllText(backup);
                string[] damaged =
                [
                    string.Empty,
                    "null",
                    "{}",
                    good[..(good.Length / 2)],
                    good.Replace("\"schema\": 1", "\"schema\": 2", StringComparison.Ordinal),
                    good.Replace("\"data\": \"", "\"data\": \"zz", StringComparison.Ordinal),
                    good.Replace("\"values\"", "\"valuez\"", StringComparison.Ordinal),
                    good.Replace("\\\\applet\"", "\\\\other\"", StringComparison.Ordinal),
                ];
                for (int i = 0; i < damaged.Length; i++)
                {
                    Expect(damaged[i] != good, $"damaged file {i} is not damaged");
                    File.WriteAllText(backup, damaged[i]);
                    Expect(Catch(() => AppletBackup.Restore(backup, key)) is InvalidOperationException, $"damaged file {i} was used");
                    Expect(File.Exists(backup), $"damaged file {i} was deleted");
                    Expect(AppletSnapshot.Capture(key).Describe() == changed, $"damaged file {i} changed the settings");
                }
            });

            Case("the guard lets the self test write only its own key", () =>
            {
                foreach (string path in new[]
                {
                    @"HKEY_CURRENT_USER\Software\BWC-E2E",
                    @"HKEY_CURRENT_USER\Software\BWC-E2E\20260101T000000Z-0a1b2c3d",
                    @"HKEY_CURRENT_USER\Software\BWC-E2E\20260101T000000Z-0a1b2c3d\applets",
                    @"HKEY_CURRENT_USER\Software\BWC-E2E\other\applet",
                    @"HKEY_LOCAL_MACHINE\Software\BWC-E2E\20260101T000000Z-0a1b2c3d\applet",
                })
                {
                    Expect(Catch(() => RegistryGuard.AssertAllowed(path)) is InvalidOperationException, $"'{path}' may be written");
                }

                Expect(Catch(() => RegistryGuard.DeleteSelftestKey(AppletKey.Regedit)) is InvalidOperationException, "the real applet key could be deleted as a self test key");
            });
        }
        finally
        {
            File.Delete(backup);
            RegistryGuard.DeleteSelftestKey(key);
        }

        Report.WriteJson(repo.SelftestJson, new JsonObject { ["tool"] = "selftest", ["allPass"] = allPass, ["cases"] = cases });
        Console.WriteLine(allPass ? "selftest: all cases passed" : "selftest: FAILED");
        return allPass ? 0 : 1;
    }

    // Settings like the ones of a user. Returns their description.
    private static string Seed(AppletKey key)
    {
        RegistryGuard.SetAppletValue(key, string.Empty, "LastKey", Sz, Text(@"Computer\HKEY_CURRENT_USER"));
        RegistryGuard.SetAppletValue(key, string.Empty, "FindFlags", Dword, [7, 0, 0, 0]);
        RegistryGuard.SetAppletValue(key, string.Empty, "View", 3, [1, 2, 3, 4]);
        RegistryGuard.SetAppletValue(key, "Favorites", "Mine", Sz, Text(@"Computer\HKEY_LOCAL_MACHINE\SOFTWARE"));
        return AppletSnapshot.Capture(key).Describe();
    }

    // What a capture changes: a value, its type, a new value, a lost value, a lost subkey and a new one.
    private static void Mutate(AppletKey key)
    {
        RegistryGuard.SetAppletValue(key, string.Empty, "LastKey", Sz, Text(@"Computer\HKEY_CURRENT_USER\Software\BWC-Oracle"));
        RegistryGuard.SetAppletValue(key, string.Empty, "FindFlags", Sz, Text("changed"));
        RegistryGuard.SetAppletValue(key, string.Empty, "New", Dword, [1, 0, 0, 0]);
        RegistryGuard.DeleteAppletValue(key, string.Empty, "View");
        RegistryGuard.DeleteAppletSubtree(key, "Favorites");
        RegistryGuard.SetAppletValue(key, @"Extra\Deep", "x", Sz, Text("x"));
    }

    private static byte[] Text(string text) => Encoding.Unicode.GetBytes(text + "\0");

    private static void Expect(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static Exception? Catch(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }
}
