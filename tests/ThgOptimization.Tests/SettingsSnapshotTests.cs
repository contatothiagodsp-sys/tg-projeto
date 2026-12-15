using System.Collections;
using System.IO;
using System.Text.Json;

namespace ThgOptimization.Tests;

public class SettingsSnapshotTests
{
    [Fact]
    public void Every_collection_is_copied()
    {
        var s = new AppSettings { OverlayItems = new List<string> { "fps" } };
        var copy = s.Snapshot();
        foreach (var p in typeof(AppSettings).GetProperties())
        {
            if (p.PropertyType == typeof(string) || p.PropertyType == typeof(byte[]) || !p.CanWrite) continue;
            if (!typeof(IEnumerable).IsAssignableFrom(p.PropertyType)) continue;
            Assert.False(ReferenceEquals(p.GetValue(s), p.GetValue(copy)), $"{p.Name} não entrou no Snapshot: a gravação ainda veria a lista viva.");
        }
    }

    [Fact]
    public void Nested_mutable_settings_are_copied_too()
    {
        var s = new AppSettings();
        s.GameProfiles["a"] = new GameProfile { Helpers = { new HelperProgram { Path = "x" } } };
        s.LcdScreens["l"] = new LcdScreenConfig { Brightness = 10 };
        s.Fans.Channels.Add(new FanChannelSettings { Id = "f" });
        var copy = s.Snapshot();
        s.GameProfiles["a"].Helpers.Clear();
        s.LcdScreens["l"].Brightness = 99;
        s.Fans.Channels[0].Id = "mudou";
        s.Fans.Channels.Clear();
        Assert.Single(copy.GameProfiles["a"].Helpers);
        Assert.Equal(10, copy.LcdScreens["l"].Brightness);
        Assert.Equal("f", copy.Fans.Channels[0].Id);
    }

    [Fact]
    public void Snapshot_keeps_the_values()
    {
        var s = new AppSettings { OcAutoProfile = 2, LightMaxFps = 15, HasVrr = true };
        s.TweakBackup["k"] = "v";
        s.BgCorePids.Add(7);
        var back = JsonSerializer.Deserialize<AppSettings>(s.SerializeSnapshot())!;
        Assert.Equal(2, back.OcAutoProfile);
        Assert.Equal(15, back.LightMaxFps);
        Assert.True(back.HasVrr);
        Assert.Equal("v", back.TweakBackup["k"]);
        Assert.Equal(new[] { 7 }, back.BgCorePids);
    }

    [Fact]
    public void Null_lists_from_an_old_file_do_not_break_the_save()
    {
        var s = JsonSerializer.Deserialize<AppSettings>("""{"OverlayItems":null,"CustomGames":null,"TweakBackup":null,"LightColorOrder":null,"GameProfiles":null,"Fans":null,"LcdScreens":null}""")!;
        Assert.NotNull(JsonSerializer.Deserialize<AppSettings>(s.SerializeSnapshot()));
    }

    [Fact]
    public async Task Changing_lists_while_saving_never_produces_broken_json()
    {
        var s = new AppSettings();
        for (int i = 0; i < 200; i++) s.BenchRecords.Add(new BenchRecord(DateTime.Now, "gpu", i, "x"));
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var writer = Task.Run(() =>
        {
            int n = 0;
            while (!stop.IsCancellationRequested)
            {
                n++;
                int value = n;
                s.Mutate(() =>
                {
                    s.BenchRecords.Insert(0, new BenchRecord(DateTime.Now, "gpu", value, "novo"));
                    if (s.BenchRecords.Count > 400) s.BenchRecords.RemoveRange(300, s.BenchRecords.Count - 300);
                    s.BgCorePids.Add(value);
                    if (s.BgCorePids.Count > 100) s.BgCorePids.Clear();
                });
                s.TweakBackup[$"k{n % 50}"] = "v"; // trava sozinho
                if (n % 50 == 0) s.TweakBackup.Clear();
            }
        });
        // Sem nenhum catch: com todo escritor na trava, a cópia nunca cruza com uma alteração nem lança.
        while (!stop.IsCancellationRequested)
            Assert.NotNull(JsonSerializer.Deserialize<AppSettings>(s.SerializeSnapshot()));
        await writer;
    }

    [Fact]
    public async Task Reading_copies_while_another_thread_changes_the_lists_never_throws()
    {
        var s = new AppSettings();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var token = stop.Token;
        const int ReaderCount = 3;
        long writes = 0, reads = 0;
        var writer = Task.Run(() =>
        {
            int n = 0;
            do
            {
                n++;
                int value = n;
                s.Mutate(() =>
                {
                    s.GameSessions.Insert(0, new GameSessionRecord(DateTime.Now, "jogo", 1, value, 1, false));
                    if (s.GameSessions.Count > 300) s.GameSessions.RemoveRange(200, s.GameSessions.Count - 200);
                    s.BenchRecords.Insert(0, new BenchRecord(DateTime.Now, "gpu", value, "x"));
                    if (s.BenchRecords.Count > 300) s.BenchRecords.Clear();
                    s.BgCorePids.Add(value);
                    if (s.BgCorePids.Count > 300) s.BgCorePids.Clear();
                    s.StoppedServices.Add("SysMain");
                    if (s.StoppedServices.Count > 300) s.StoppedServices.Clear();
                });
                Interlocked.Increment(ref writes);
            }
            while (!token.IsCancellationRequested);
        });
        // Sem nenhum catch: com o selector inteiro sob a trava, a enumeração nunca cruza com uma alteração.
        // O do-while garante que cada leitor leia ao menos uma vez, mesmo num PC lento em que a trava fica quase toda com quem escreve.
        var readers = Enumerable.Range(0, ReaderCount).Select(reader => Task.Run(() =>
        {
            do
            {
                _ = s.CopyList(x => x.GameSessions);
                _ = s.CopyList(x => x.BenchRecords.Where(r => r.Test == "gpu"));
                _ = s.CopyList(x => x.BgCorePids);
                _ = s.Read(x => x.StoppedServices.Count(n => n == "SysMain"));
                Interlocked.Increment(ref reads);
            }
            while (!token.IsCancellationRequested);
        })).ToList();
        await writer;
        await Task.WhenAll(readers);
        Assert.True(Interlocked.Read(ref writes) > 0);
        Assert.True(Interlocked.Read(ref reads) >= ReaderCount);
    }

    [Fact]
    public void Copied_list_does_not_follow_the_original()
    {
        var s = new AppSettings();
        s.BgCorePids.Add(1);
        var copy = s.CopyList(x => x.BgCorePids);
        s.Mutate(() => s.BgCorePids.Add(2));
        Assert.Equal(new[] { 1 }, copy);
    }

    /// <summary>Com cada coleção do arquivo em null, lidas por reflexão: uma lista nova entra sozinha na conferência.</summary>
    [Fact]
    public void Migration_replaces_every_null_collection_from_the_file()
    {
        var names = typeof(AppSettings).GetProperties()
            .Where(p => p.CanWrite && p.PropertyType != typeof(string) && typeof(IEnumerable).IsAssignableFrom(p.PropertyType))
            .Select(p => p.Name).Append(nameof(AppSettings.Fans)).ToList();
        string json = "{" + string.Join(",", names.Select(n => $"\"{n}\":null")) + "}";
        var s = JsonSerializer.Deserialize<AppSettings>(json)!;
        Assert.Null(s.GameSessions); // o desserializador realmente deixa null: é o caso que a migração cobre

        Infrastructure.SettingsMigration.Apply(s, logicalProcessors: 16);

        // Nestes, null significa alguma coisa: "itens padrão" e "sem cópia".
        foreach (string name in names.Except(new[] { nameof(AppSettings.OverlayItems), nameof(AppSettings.ComDbBackup) }))
            Assert.NotNull(typeof(AppSettings).GetProperty(name)!.GetValue(s));
        Assert.Null(s.OverlayItems);
        Assert.Null(s.ComDbBackup);
        Assert.Equal(5, s.OcProfiles.Count);
        Assert.NotNull(JsonSerializer.Deserialize<AppSettings>(s.SerializeSnapshot()));
    }

    [Fact]
    public void Migration_removes_null_items_of_dictionaries_and_null_nested_lists()
    {
        var s = JsonSerializer.Deserialize<AppSettings>("""
            {"GameProfiles":{"a":null,"b":{"Helpers":null}},"LcdScreens":{"x":null},"Fans":{"Channels":null}}
            """)!;

        Infrastructure.SettingsMigration.Apply(s, logicalProcessors: 16);

        Assert.Equal(new[] { "b" }, s.GameProfiles.Keys);
        Assert.Empty(s.GameProfiles["b"].Helpers);
        Assert.Empty(s.LcdScreens);
        Assert.Empty(s.Fans.Channels);
    }

    [Fact]
    public void Legacy_sanitize_accepts_a_file_with_null_collections()
    {
        var s = JsonSerializer.Deserialize<AppSettings>("""{"GameProfiles":null,"StartupRemoved":null,"TweakBackup":null}""")!;
        LegacySettingsMigration.Sanitize(s);
        Assert.Empty(s.GameProfiles);
        Assert.Empty(s.StartupRemoved);
        Assert.Empty(s.TweakBackup);
    }

    [Fact]
    public void Tweak_backup_keeps_its_json_format()
    {
        var s = new AppSettings();
        s.TweakBackup["a"] = "1";
        s.TweakBackup["b"] = null;
        string json = s.SerializeSnapshot();
        Assert.Contains("\"a\": \"1\"", json);
        var back = JsonSerializer.Deserialize<AppSettings>("""{"TweakBackup":{"a":"1","b":null}}""")!;
        Assert.Equal("1", back.TweakBackup["a"]);
        Assert.True(back.TweakBackup.ContainsKey("b"));
        Assert.Null(back.TweakBackup.GetValueOrDefault("nao-existe"));
    }

    [Fact]
    public void Tweak_backup_can_be_changed_while_enumerating()
    {
        var map = new SettingsMap { ["a"] = "1", ["b"] = "2" };
        foreach (var kv in map) map.Remove(kv.Key);
        Assert.Empty(map);
    }

    [Fact]
    public void Every_settings_list_write_outside_the_settings_goes_through_the_lock()
    {
        // A trava só protege se todo escritor a usar: uma alteração solta volta a poder derrubar o Save.
        string[] lists = { "BenchRuns", "BenchRecords", "StartupRemoved", "LightColorOrder", "GameProfiles", "CustomGames", "SuspendedPids", "BgCorePids", "ClientDemotedPids",
                           "StoppedServices", "Captures", "BenchLabSessions", "AbComparisons", "RemovedApps", "GameSessions", "OcProfiles", "LcdScreens" };
        var write = new System.Text.RegularExpressions.Regex($@"(?:_settings|_s|\bs|st)\.({string.Join("|", lists)})(?:\.(?:Add|AddRange|Insert|Remove|RemoveAll|RemoveAt|RemoveRange|Clear)\(|\[[^\]]+\]\s*=[^=])");
        foreach (string path in Directory.EnumerateFiles(RepoText.CoreRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}tests{Path.DirectorySeparatorChar}") || path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") || Path.GetFileName(path) is "AppSettings.cs" or "AppLog.cs") continue;
            string[] lines = File.ReadAllLines(path);
            for (int i = 0; i < lines.Length; i++)
            {
                if (!write.IsMatch(lines[i])) continue;
                string around = string.Join("\n", lines[Math.Max(0, i - 4)..(i + 1)]);
                Assert.True(around.Contains(".Mutate("), $"{Path.GetFileName(path)}:{i + 1} altera uma lista das configurações fora de Mutate: {lines[i].Trim()}");
            }
        }
    }

    [Fact]
    public async Task L009_stale_snapshot_A_cannot_overwrite_newer_revision_B_on_disk()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thg-l009-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var vault = Infrastructure.CryptoVault.ForDirectory(dir, "S-1-5-21-l009");
            var s = new AppSettings { OcAutoProfile = 1 };
            s.TweakBackup["rev"] = "A";

            using var snapshotATaken = new ManualResetEventSlim(false);
            using var releaseWriterA = new ManualResetEventSlim(false);

            var taskA = Task.Run(() => s.SaveTo(dir, vault, beforeIoLock: () =>
            {
                snapshotATaken.Set();
                Assert.True(releaseWriterA.Wait(TimeSpan.FromSeconds(10)));
            }));

            Assert.True(snapshotATaken.Wait(TimeSpan.FromSeconds(10)));

            // B atualiza e grava por completo enquanto A está suspenso antes do escritor.
            s.Mutate(() => s.OcAutoProfile = 2);
            s.TweakBackup["rev"] = "B";
            s.SaveTo(dir, vault);

            // Libera A; a revisão de A já foi superada por B e deve ser descartada dentro do escritor.
            releaseWriterA.Set();
            await taskA;

            var reopened = AppSettings.LoadFrom(dir, vault);
            Assert.Equal(2, reopened.OcAutoProfile);
            Assert.Equal("B", reopened.TweakBackup["rev"]);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void L040_missing_or_unreadable_settings_reads_backups_independently_and_survives_reopens()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thg-l040-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var vault = Infrastructure.CryptoVault.ForDirectory(dir, "S-1-5-21-l040");
            var seed = new AppSettings();
            seed.TweakBackup["power"] = "381b4222-f694-41f0-9685-ff5bb260df2e";
            seed.TweakBackup["clean.diagtrack"] = "2";
            seed.SaveTo(dir, vault);

            // Caso 1: settings.json e settings.json.bak ausentes, backups.json válido.
            File.Delete(Path.Combine(dir, "settings.json"));
            if (File.Exists(Path.Combine(dir, "settings.json.bak")))
                File.Delete(Path.Combine(dir, "settings.json.bak"));

            var open1 = AppSettings.LoadFrom(dir, vault);
            Assert.True(open1.IncompleteLoad);
            Assert.Equal("381b4222-f694-41f0-9685-ff5bb260df2e", open1.TweakBackup["power"]);
            Assert.Equal("2", open1.TweakBackup["clean.diagtrack"]);

            open1.SaveTo(dir, vault);
            var open2 = AppSettings.LoadFrom(dir, vault);
            Assert.Equal("381b4222-f694-41f0-9685-ff5bb260df2e", open2.TweakBackup["power"]);
            Assert.Equal("2", open2.TweakBackup["clean.diagtrack"]);

            // Caso 2: settings.json e .bak ilegíveis; backups.json e sessions.json válidos são lidos independentemente.
            File.WriteAllBytes(Path.Combine(dir, "settings.json"), new byte[] { 0x01, 0x02, 0xFF, 0x00 });
            File.WriteAllBytes(Path.Combine(dir, "settings.json.bak"), new byte[] { 0x03, 0x04, 0xFF, 0x00 });

            var open3 = AppSettings.LoadFrom(dir, vault);
            Assert.True(open3.IncompleteLoad);
            Assert.Contains("settings.json", open3.UnreadableFiles);
            Assert.Equal("381b4222-f694-41f0-9685-ff5bb260df2e", open3.TweakBackup["power"]);
            Assert.Equal("2", open3.TweakBackup["clean.diagtrack"]);
            Assert.Equal(2, Directory.GetFiles(dir, "settings.json*.ilegivel-*").Length);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }
}

public class SettingsGenerationStoreTests
{
    private static Infrastructure.SettingsGenerationDocuments Docs(int marker) => new(
        SettingsJson: $$$"""{"SettingsVersion":3,"LastSeenVersion":"3.2.1","OcAutoProfile":{{{marker}}}}""",
        BackupsJson: $$$"""{"TweakBackup":{"power":"origem-{{{marker}}}"},"PendingMeasurement":{"Kind":"timer","Game":"jogo-{{{marker}}}","TimerOff":false,"BenchmarkKind":"session","Timestamp":"2026-12-15T10:00:00Z","StateAtStart":false,"Reminded":false}}""",
        SessionsJson: $$$"""{"BenchRecords":[{"Date":"2026-12-15T10:00:00Z","Test":"gpu","Score":{{{marker * 100}}},"Summary":"geracao {{{marker}}}"}],"GameSessions":[]}""");

    private static void AssertGeneration(Infrastructure.SettingsGeneration? generation, long expectedGeneration, long? expectedMarker = null)
    {
        long marker = expectedMarker ?? expectedGeneration;
        Assert.NotNull(generation);
        Assert.Equal(expectedGeneration, generation!.Generation);
        using var settings = JsonDocument.Parse(generation.Documents.SettingsJson);
        Assert.Equal(marker, settings.RootElement.GetProperty("OcAutoProfile").GetInt64());
        using var backups = JsonDocument.Parse(generation.Documents.BackupsJson);
        Assert.Equal($"origem-{marker}", backups.RootElement.GetProperty("TweakBackup").GetProperty("power").GetString());
        Assert.Equal($"jogo-{marker}", backups.RootElement.GetProperty("PendingMeasurement").GetProperty("Game").GetString());
        using var sessions = JsonDocument.Parse(generation.Documents.SessionsJson);
        var record = sessions.RootElement.GetProperty("BenchRecords")[0];
        Assert.Equal(marker * 100, record.GetProperty("Score").GetDouble());
        Assert.Equal($"geracao {marker}", record.GetProperty("Summary").GetString());
    }

    [Fact]
    public void L060_writer_publishes_backups_first_and_index_last_and_reader_returns_latest_generation()
    {
        var storage = new FakeGenerationStorage();
        var writer = new Infrastructure.SettingsGenerationWriter(storage);

        long first = writer.Write(Docs(1));
        Assert.Equal(1, first);
        Assert.Equal(new[]
        {
            Infrastructure.SettingsGenerationFormat.DocumentPath(1, Infrastructure.SettingsGenerationFormat.BackupsDocument),
            Infrastructure.SettingsGenerationFormat.DocumentPath(1, Infrastructure.SettingsGenerationFormat.SessionsDocument),
            Infrastructure.SettingsGenerationFormat.DocumentPath(1, Infrastructure.SettingsGenerationFormat.SettingsDocument),
            Infrastructure.SettingsGenerationFormat.IndexPath,
        }, storage.Writes);

        long second = writer.Write(Docs(2));
        Assert.Equal(2, second);
        Assert.Equal(Infrastructure.SettingsGenerationFormat.IndexPath, storage.Writes[^1]);
        AssertGeneration(new Infrastructure.SettingsGenerationReader(storage).Read(), 2);

        // O diário de originais da geração anterior continua guardado, mesmo depois de publicar a nova.
        string oldBackupsPath = Infrastructure.SettingsGenerationFormat.DocumentPath(1, Infrastructure.SettingsGenerationFormat.BackupsDocument);
        Assert.True(storage.Exists(oldBackupsPath));
        Assert.Contains("origem-1", storage.ReadText(oldBackupsPath));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void L060_interruption_after_each_file_and_before_index_keeps_the_previous_generation(int failBeforeWrite)
    {
        var storage = new FakeGenerationStorage();
        var writer = new Infrastructure.SettingsGenerationWriter(storage);
        writer.Write(Docs(1));
        storage.Writes.Clear();

        storage.FailBeforeWrite = failBeforeWrite;
        Assert.Throws<IOException>(() => writer.Write(Docs(2)));

        Assert.Equal(failBeforeWrite - 1, storage.Writes.Count);
        Assert.DoesNotContain(storage.Writes, path => path == Infrastructure.SettingsGenerationFormat.IndexPath);
        if (failBeforeWrite == 4)
        {
            // Os três arquivos novos existem, mas sem o índice a geração não é confirmada.
            Assert.True(storage.Exists(Infrastructure.SettingsGenerationFormat.DocumentPath(2, Infrastructure.SettingsGenerationFormat.SettingsDocument)));
            Assert.True(storage.Exists(Infrastructure.SettingsGenerationFormat.DocumentPath(2, Infrastructure.SettingsGenerationFormat.BackupsDocument)));
            Assert.True(storage.Exists(Infrastructure.SettingsGenerationFormat.DocumentPath(2, Infrastructure.SettingsGenerationFormat.SessionsDocument)));
        }

        AssertGeneration(new Infrastructure.SettingsGenerationReader(storage).Read(), 1);

        // Depois da interrupção, a próxima gravação completa avança sem sobrescrever a tentativa anterior.
        storage.FailBeforeWrite = null;
        long recovered = writer.Write(Docs(2));
        Assert.True(recovered > 1);
        AssertGeneration(new Infrastructure.SettingsGenerationReader(storage).Read(), recovered, 2);
    }

    [Fact]
    public void L060_first_write_interrupted_before_index_is_not_confirmed()
    {
        var storage = new FakeGenerationStorage { FailBeforeWrite = 4 };
        var writer = new Infrastructure.SettingsGenerationWriter(storage);
        Assert.Throws<IOException>(() => writer.Write(Docs(1)));

        Assert.True(storage.Exists(Infrastructure.SettingsGenerationFormat.DocumentPath(1, Infrastructure.SettingsGenerationFormat.SettingsDocument)));
        Assert.Null(new Infrastructure.SettingsGenerationReader(storage).Read());

        storage.FailBeforeWrite = null;
        Assert.Equal(2, writer.Write(Docs(2)));
        AssertGeneration(new Infrastructure.SettingsGenerationReader(storage).Read(), 2);
    }

    [Fact]
    public void L060_reader_rejects_incomplete_or_mismatched_generation_and_selects_previous_complete()
    {
        static FakeGenerationStorage Seed()
        {
            var storage = new FakeGenerationStorage();
            var writer = new Infrastructure.SettingsGenerationWriter(storage);
            writer.Write(Docs(1));
            writer.Write(Docs(2));
            return storage;
        }

        // Falta um dos três arquivos da geração confirmada pelo índice.
        var missing = Seed();
        missing.Remove(Infrastructure.SettingsGenerationFormat.DocumentPath(2, Infrastructure.SettingsGenerationFormat.SettingsDocument));
        AssertGeneration(new Infrastructure.SettingsGenerationReader(missing).Read(), 1);

        // Um documento da geração 1 misturado no lugar de um da geração 2.
        var mismatched = Seed();
        string gen1Sessions = mismatched.ReadText(Infrastructure.SettingsGenerationFormat.DocumentPath(1, Infrastructure.SettingsGenerationFormat.SessionsDocument))!;
        mismatched.Corrupt(Infrastructure.SettingsGenerationFormat.DocumentPath(2, Infrastructure.SettingsGenerationFormat.SessionsDocument), gen1Sessions);
        AssertGeneration(new Infrastructure.SettingsGenerationReader(mismatched).Read(), 1);

        // Arquivo corrompido.
        var corrupt = Seed();
        corrupt.Corrupt(Infrastructure.SettingsGenerationFormat.DocumentPath(2, Infrastructure.SettingsGenerationFormat.BackupsDocument), "não é json");
        AssertGeneration(new Infrastructure.SettingsGenerationReader(corrupt).Read(), 1);

        // Sem índice válido não há geração confirmada, mesmo com os três arquivos completos.
        var noIndex = Seed();
        noIndex.Remove(Infrastructure.SettingsGenerationFormat.IndexPath);
        Assert.Null(new Infrastructure.SettingsGenerationReader(noIndex).Read());
    }

    private sealed class FakeGenerationStorage : Infrastructure.ISettingsGenerationStorage
    {
        private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);
        public List<string> Writes { get; } = new();
        public int? FailBeforeWrite { get; set; }

        public bool Exists(string path) => _files.ContainsKey(path);

        public string? ReadText(string path) => _files.TryGetValue(path, out string? content) ? content : null;

        public void WriteText(string path, string content)
        {
            if (FailBeforeWrite == Writes.Count + 1) throw new IOException("interrupção simulada");
            Writes.Add(path);
            _files[path] = content;
        }

        public IReadOnlyList<string> EnumeratePaths() => _files.Keys.OrderBy(path => path, StringComparer.Ordinal).ToArray();

        public void Remove(string path) => _files.Remove(path);

        public void Corrupt(string path, string content) => _files[path] = content;
    }
}
