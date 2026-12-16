using System;
using System.IO;
using System.Linq;

internal sealed unsafe class ProfileTests : IDriver, IProfileSession
{
    private uint? value = 0, pending;
    private bool ignoreSave, exists = true, disposed, changeBeforeApply;
    private string name = "Example";
    private int saves;

    public void InSession(Action<IProfileSession> work)
    {
        pending = value;
        work(this);
        if (changeBeforeApply) { exists = true; changeBeforeApply = false; }
    }

    public IntPtr Find(AppTarget target, out string binding)
    {
        binding = target.Key;
        return exists ? new IntPtr(1) : IntPtr.Zero;
    }

    public NvApi.Profile Info(IntPtr profile)
    {
        var info = new NvApi.Profile { NumApps = 1, NumSettings = pending.HasValue ? 1u : 0u };
        for (int i = 0; i < name.Length; i++) info.ProfileName[i] = name[i];
        return info;
    }

    public bool HasProfile(string n) => exists && name == n;
    public NvApi.Profile RequirePrivate(IntPtr p) => Info(p);
    public bool IsProtected(IntPtr p, NvApi.Profile info) => false;
    public IntPtr CreateFor(AppTarget target, out string binding)
    {
        exists = true;
        pending = null;
        return Find(target, out binding);
    }
    public uint? ReadLocal(IntPtr profile, uint id) => pending;
    public void Write(IntPtr profile, uint id, uint? v) { pending = v; }
    public void Delete(IntPtr profile) { exists = false; }
    public void Commit() { saves++; if (!ignoreSave) value = pending; }
    public void Dispose() { disposed = true; }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new Exception(description);
        Console.WriteLine("PASS " + description);
    }

    public static void Main()
    {
        var directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        try
        {
            var file = new LogFile(directory.FullName);
            var driver = new ProfileTests();
            var target = new AppTarget { Name = "Tests.exe", Path = typeof(ProfileTests).Assembly.Location };
            using (var engine = new Engine(file, driver))
            {
                engine.Start(new AppRow[0]);
                engine.ApplyTargets(new[] { target });
                var entry = engine.Log.Entries.Single();
                Check(entry.State == LogState.Applied && driver.value == 1, "apply and read back");
                driver.name = "Other";
                engine.Verify();
                Check(entry.State == LogState.Conflict, "different profile with identical value");
                driver.name = "Example";
                driver.value = 2;
                engine.SetAutoRestore(true);
                engine.RestoreLost();
                Check(entry.State == LogState.Conflict && driver.saves == 1 && driver.value == 2, "preserve external edit");
                driver.value = null;
                engine.RestoreLost();
                Check(entry.State == LogState.Conflict && driver.saves == 1, "preserve removed override");
                driver.value = 1;
                driver.ignoreSave = true;
                var report = engine.Rollback(entry);
                Check(entry.State == LogState.RollbackPending && !report.Summary.Contains("restored") &&
                    file.Load().Entries.Single().State == LogState.RollbackPending, "unconfirmed rollback stays pending");
                driver.ignoreSave = false;
                engine.Rollback(entry);
                Check(entry.State == LogState.RolledBack && driver.value == 0, "retry rollback");
                driver.exists = false;
                engine.ApplyTargets(new[] { target });
                driver.exists = false;
                int before = driver.saves;
                driver.changeBeforeApply = true;
                engine.RestoreLost();
                Check(driver.saves == before, "profile reappeared between sessions");
                driver.exists = false;
                engine.RestoreLost();
                Check(driver.saves == before + 1 && engine.Log.Entries.Single().State == LogState.Applied,
                    "recreate missing owned profile");
                engine.Rollback(engine.Log.Entries.Single());
                Check(!driver.exists && engine.Log.Entries.Single().State == LogState.RolledBack, "verify deleted profile");
            }
            Check(driver.disposed, "dispose driver");
            string path = Path.Combine(directory.FullName, "log-v2.json");
            string last = File.ReadAllText(path);
            file.Save(new LogData());
            Check(File.ReadAllText(path + ".bak") == last, "rotate backup");
            File.WriteAllText(path, "{");
            bool refused = false;
            try { file.Load(); } catch (InvalidDataException) { refused = true; }
            Check(refused && File.ReadAllText(path + ".bak") == last, "preserve backup on corrupt log");
        }
        finally { directory.Delete(true); }
    }
}
