using Eling.Core.Docs;
using Eling.Core.Docs.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Eling.Core.Tests;

public sealed class SqliteDocsIndexSectionFtsTests
{
    [Fact]
    public async Task Index_StoresEachSectionOwnTextInFts()
    {
        var path = Path.Combine(Path.GetTempPath(), "eling-docs-fts-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var index = new SqliteDocsIndex(path);
            var id = DocId.NewId();
            var status = new DocStatusValue(DocKind.Doc, 0);
            var doc = new Doc(id, "ws1", "docs/example.md", DocKind.Doc, "Example", status, "specs", 0,
                false, null, 0, 0, "hash", DateTimeOffset.UtcNow);
            // Same coordinates HeadingChunker produces for this body.
            var body = "# Alpha\nplain\nmore\n# Beta\nneedle here\nend";
            var sections = new List<DocSection>
            {
                new(id, "alpha", "Alpha", 1, 1, 3, status),
                new(id, "beta", "Beta", 1, 4, 6, status),
            };

            await index.IndexAsync(doc, sections, [], body);

            await using var connection = new SqliteConnection($"Data Source={path}");
            await connection.OpenAsync();
            await using var count = connection.CreateCommand();
            // Only the Beta section contains the word, so only its FTS row may match.
            count.CommandText = "SELECT COUNT(*) FROM docs_fts_porter WHERE docs_fts_porter MATCH 'needle';";
            var matches = Convert.ToInt64(await count.ExecuteScalarAsync());

            await using var rows = connection.CreateCommand();
            rows.CommandText = "SELECT rowid, body FROM docs_fts_porter ORDER BY rowid;";
            var bodies = new List<string>();
            await using (var reader = await rows.ExecuteReaderAsync())
                while (await reader.ReadAsync()) bodies.Add(reader.GetString(1));

            // Fails with the stored text in the message, showing whether the
            // full document body leaked into the first section's row.
            Assert.DoesNotContain("needle", bodies[0]);
            Assert.Equal(1L, matches);
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var candidate = path + suffix;
                try { if (File.Exists(candidate)) File.Delete(candidate); }
                catch (IOException ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
            }
        }
    }
}
