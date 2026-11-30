using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using BrightVision.Export;

internal static class DocumentIdentityFixture
{
    private static readonly List<object> checks = new List<object>();
    private sealed class FakeDocument
    {
        internal string ProjectUid, Path, TypeName, Parameter, Texture;
        internal int TypeId;
        internal object NativeDocument = new object();
        // Model the documented Revit contract: wrappers of the same opened
        // document compare equal; distinct documents may have colliding hashes.
        public override bool Equals(object other) { var document = other as FakeDocument; return document != null && Object.ReferenceEquals(NativeDocument, document.NativeDocument); }
        public override int GetHashCode() { return 7; }
    }
    private static void Check(bool condition, string name)
    { if (!condition) throw new InvalidOperationException(name); checks.Add(new Dictionary<string, object> { { "name", name }, { "result", "PASS" } }); }
    private static string Hash(string text)
    { using (SHA256 sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "").ToLowerInvariant(); }
    private static DocumentIdentityRecord Identity(DocumentIdentityRegistry registry, FakeDocument document)
    { return registry.GetOrAdd(document, document.Path, document.ProjectUid, document.TypeName); }
    private static string GetType(Dictionary<DocumentCacheKey, string> cache, FakeDocument document, ref int reads)
    {
        DocumentCacheKey key = new DocumentCacheKey(document, document.TypeId.ToString()); string value;
        if (!cache.TryGetValue(key, out value)) { value = document.TypeName; cache.Add(key, value); reads++; }
        return value;
    }
    private static int Main(string[] args)
    {
        try
        {
            var structure = new FakeDocument { ProjectUid = "same-project-info-uid", Path = @"G:\project\structure.rvt", TypeId = 1218597, TypeName = "Structural framing 68", Parameter = "structural-value", Texture = @"G:\structure.png" };
            var plumbing = new FakeDocument { ProjectUid = structure.ProjectUid, Path = @"G:\project\MEP.rvt", TypeId = structure.TypeId, TypeName = "Threaded cross", Parameter = "plumbing-value", Texture = @"G:\plumbing.png" };
            string legacyA = Hash(structure.ProjectUid).Substring(0, 24) + "|" + structure.TypeId;
            string legacyB = Hash(plumbing.ProjectUid).Substring(0, 24) + "|" + plumbing.TypeId;
            var legacy = new Dictionary<string, string>(); legacy.Add(legacyA, structure.TypeName);
            Check(legacyA == legacyB && legacy[legacyB] != plumbing.TypeName, "legacy same ProjectInformation UID + integer TypeId reproduces the wrong donor type");
            var typeCache = new Dictionary<DocumentCacheKey, string>(); int reads = 0;
            Check(GetType(typeCache, structure, ref reads) == structure.TypeName && GetType(typeCache, plumbing, ref reads) == plumbing.TypeName, "different native documents preserve both type names with colliding native IDs");
            Check(reads == 2 && typeCache.Count == 2, "each distinct document is read once");
            for (int i = 0; i < 20; i++) Check(GetType(typeCache, plumbing, ref reads) == plumbing.TypeName, "same-document repeated placement reads correct cached type " + i);
            Check(reads == 2, "normal same-document reuse avoids extra native type reads");
            Check(structure.GetHashCode() == plumbing.GetHashCode() && !new DocumentCacheKey(structure, "338").Equals(new DocumentCacheKey(plumbing, "338")), "distinct native documents stay isolated despite colliding runtime hashes");
            Check(new DocumentCacheKey(structure, "338").Equals(new DocumentCacheKey(structure, "338")), "same document and same local ID compare equal");
            Check(!new DocumentCacheKey(structure, "338").Equals(new DocumentCacheKey(structure, "339")), "different local IDs in one document remain separate");
            var values = new Dictionary<DocumentCacheKey, string>();
            foreach (string local in new[] { "instance:same-uid", "family:same-uid", "type:same-uid", "level:123" })
            {
                values.Add(new DocumentCacheKey(structure, local), structure.Parameter);
                values.Add(new DocumentCacheKey(plumbing, local), plumbing.Parameter);
                Check(values[new DocumentCacheKey(structure, local)] == structure.Parameter && values[new DocumentCacheKey(plumbing, local)] == plumbing.Parameter, "parameter/shared-property/level namespace isolates " + local);
            }
            var documentTextures = new Dictionary<FakeDocument, Dictionary<string, string>>(DocumentRuntimeIdentityComparer<FakeDocument>.Instance);
            documentTextures.Add(structure, new Dictionary<string, string> { { "material:17", structure.Texture } });
            documentTextures.Add(plumbing, new Dictionary<string, string> { { "material:17", plumbing.Texture } });
            Check(documentTextures[structure]["material:17"] == structure.Texture && documentTextures[plumbing]["material:17"] == plumbing.Texture, "attachment material ID binding is isolated by native document identity");
            var registry = new DocumentIdentityRegistry("fixture-session-a");
            DocumentIdentityRecord a = Identity(registry, structure), b = Identity(registry, plumbing);
            var sameNativeWrapper = new FakeDocument { NativeDocument = structure.NativeDocument, ProjectUid = structure.ProjectUid, Path = structure.Path, TypeId = structure.TypeId, TypeName = structure.TypeName };
            Check(!Object.ReferenceEquals(structure, sameNativeWrapper) && structure.Equals(sameNativeWrapper), "fixture models multiple wrappers for one native opened document");
            Check(GetType(typeCache, sameNativeWrapper, ref reads) == structure.TypeName && reads == 2, "same-native different-wrapper reuses its existing type cache entry");
            Check(Object.ReferenceEquals(a, Identity(registry, sameNativeWrapper)), "same-native different-wrapper reuses one package scope");
            Check(documentTextures[sameNativeWrapper]["material:17"] == structure.Texture, "same-native wrapper resolves the existing attachment/material index");
            Check(a.Scope != b.Scope && a.CandidateHash != b.CandidateHash, "same project UID in different saved paths receives separate package scopes");
            Check(Object.ReferenceEquals(a, Identity(registry, structure)), "one document retains its identity across repeated links");
            string sharedTypeA = "p-" + Hash(a.Scope + "|type|same-native-uid"), sharedTypeB = "p-" + Hash(b.Scope + "|type|same-native-uid");
            Check(sharedTypeA != sharedTypeB, "shared type property IDs cannot merge different documents");
            string firstPlacement = Hash(a.Scope + "|link-one|same-element-uid"), nextPlacement = Hash(a.Scope + "|link-two|same-element-uid");
            Check(firstPlacement != nextPlacement && Object.ReferenceEquals(a, Identity(registry, structure)), "repeated links share document identity but keep placement-specific component IDs");
            var wrapper = new FakeDocument { ProjectUid = structure.ProjectUid, Path = structure.Path, TypeId = structure.TypeId, TypeName = "Different wrapper state" };
            DocumentIdentityRecord alias = Identity(registry, wrapper);
            Check(alias.Scope != a.Scope && alias.CandidateHash == a.CandidateHash, "same path and same UID in distinct native documents never merge scopes");
            Check(alias.AmbiguousCandidate && a.AmbiguousCandidate, "both records disclose ambiguous persistent candidates");
            Check(GetType(typeCache, wrapper, ref reads) == wrapper.TypeName && reads == 3, "same-path distinct native document cannot reuse another document's type object");
            Check(Object.ReferenceEquals(a, registry.GetOrAdd(structure, @"G:\renamed-mid-run.rvt", "changed-uid", "renamed")), "identity is frozen at first observation during one export");
            var caseWrapper = new FakeDocument { ProjectUid = structure.ProjectUid, Path = @"g:\PROJECT\structure.rvt", TypeName = "case wrapper" };
            DocumentIdentityRecord caseRecord = Identity(registry, caseWrapper);
            Check(caseRecord.CandidateHash == a.CandidateHash && caseRecord.Scope != a.Scope && caseRecord.Scope != alias.Scope, "Windows path case normalization never defeats object isolation");
            var secondExport = new DocumentIdentityRegistry("fixture-session-b");
            DocumentIdentityRecord repeatSaved = Identity(secondExport, new FakeDocument { ProjectUid = plumbing.ProjectUid, Path = plumbing.Path, TypeName = plumbing.TypeName });
            Check(repeatSaved.Scope == b.Scope, "nonambiguous saved-path candidate is deterministic across exports");
            DocumentIdentityRecord renamed = Identity(secondExport, new FakeDocument { ProjectUid = plumbing.ProjectUid, Path = @"G:\project\renamed-MEP.rvt", TypeName = plumbing.TypeName });
            Check(renamed.Scope != b.Scope, "rename/move changes saved locator identity as documented");
            var unsavedA = new FakeDocument { ProjectUid = structure.ProjectUid, Path = "", TypeName = "Project1" };
            var unsavedB = new FakeDocument { ProjectUid = structure.ProjectUid, Path = null, TypeName = "Project1" };
            DocumentIdentityRecord u1 = Identity(registry, unsavedA), u2 = Identity(registry, unsavedB), u3 = Identity(secondExport, unsavedA);
            Check(u1.Scope != u2.Scope && u1.Scope != u3.Scope && u1.CandidateHash == null, "unsaved same-name same-UID documents use explicit session-only identities");
            Check(u1.Stability == "session-only-unsaved-or-missing-locator", "unsaved identity makes no persistent identity promise");
            string encoded = Json.Encode(registry.ToManifest());
            Check(encoded.Contains("BV.DocumentIdentity/2") && encoded.Contains("Document.Equals/GetHashCode"), "manifest declares version2 and native document identity contract");
            Check(encoded.Contains("GetFingerprintGUID absent") && encoded.Contains("DocumentVersion GUID is revision-sensitive"), "manifest does not invent a persistent GUID contract");
            Check(!encoded.Contains("G:\\\\project") && !encoded.Contains("G:\\\\clone"), "manifest does not expose raw local paths");
            Check(encoded.Contains("no-cross-export-guarantee") && encoded.Contains("rename/move"), "manifest records collision and rename stability boundaries");
            bool rejected = false; try { new DocumentCacheKey(null, "x"); } catch (ArgumentNullException) { rejected = true; }
            Check(rejected, "null document cache identity is rejected");
            File.WriteAllText(args[0], Json.Encode(new Dictionary<string, object> { { "result", "PASS" }, { "checks", checks.Count }, { "cases", checks }, { "legacyCollisionReproduced", true }, { "nativeRevitApiUsed", false }, { "testChangesProduction", false }, { "documentIdentityManifest", registry.ToManifest() } }), new UTF8Encoding(false));
            Console.WriteLine("PASS: " + checks.Count + " document identity/cache assertions."); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
