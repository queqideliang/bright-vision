// Copyright 2026 BRIGHT VISION. SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace BrightVision.Export
{
    // Revit Document.Equals/GetHashCode identify the same currently opened
    // document across wrappers. Neither pathname, ProjectInformation.UniqueId,
    // nor the hash value alone is a runtime document identity.
    internal struct DocumentCacheKey : IEquatable<DocumentCacheKey>
    {
        private readonly object document;
        private readonly string localKey;
        internal int LocalKeyLength { get { return localKey == null ? 0 : localKey.Length; } }
        internal DocumentCacheKey(object document, string localKey)
        {
            if (document == null) throw new ArgumentNullException("document");
            if (localKey == null) throw new ArgumentNullException("localKey");
            this.document = document; this.localKey = localKey;
        }
        public bool Equals(DocumentCacheKey other)
        { return Object.Equals(document, other.document) && String.Equals(localKey, other.localKey, StringComparison.Ordinal); }
        public override bool Equals(object other) { return other is DocumentCacheKey && Equals((DocumentCacheKey)other); }
        public override int GetHashCode()
        { unchecked { return (document == null ? 0 : document.GetHashCode()) * 397 ^ (localKey == null ? 0 : StringComparer.Ordinal.GetHashCode(localKey)); } }
    }

    internal sealed class DocumentRuntimeIdentityComparer<T> : IEqualityComparer<T> where T : class
    {
        internal static readonly DocumentRuntimeIdentityComparer<T> Instance = new DocumentRuntimeIdentityComparer<T>();
        private DocumentRuntimeIdentityComparer() { }
        public bool Equals(T left, T right) { return Object.Equals(left, right); }
        public int GetHashCode(T value) { return value == null ? 0 : value.GetHashCode(); }
    }

    internal sealed class DocumentIdentityRecord
    {
        internal string Scope, CandidateHash, PathHash, Title, Stability;
        internal int RuntimeOrdinal;
        internal bool AmbiguousCandidate;
        internal Dictionary<string, object> ToManifest()
        {
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "documentScope", Scope }, { "sourceDocument", Title }, { "runtimeDocumentOrdinal", RuntimeOrdinal },
                { "stableCandidateHash", CandidateHash }, { "sourceLocatorHash", PathHash },
                { "stability", Stability },
                { "ambiguousCandidate", AmbiguousCandidate }
            };
        }
    }

    // Package identity and cache identity are deliberately separate. Saved
    // locator + project UID is only a stable candidate. A distinct opened
    // document always receives a distinct scope, even when every descriptor is
    // identical; wrappers equal under Document.Equals reuse the same record.
    // Equality runs on the export callback thread. No model reads or file I/O.
    internal sealed class DocumentIdentityRegistry
    {
        private readonly string sessionId;
        private readonly Dictionary<object, DocumentIdentityRecord> records = new Dictionary<object, DocumentIdentityRecord>(DocumentRuntimeIdentityComparer<object>.Instance);
        private readonly Dictionary<string, List<DocumentIdentityRecord>> candidates = new Dictionary<string, List<DocumentIdentityRecord>>(StringComparer.Ordinal);
        private readonly HashSet<string> allocatedScopes = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<DocumentIdentityRecord> order = new List<DocumentIdentityRecord>();
        internal DocumentIdentityRegistry() : this(Guid.NewGuid().ToString("N")) { }
        internal DocumentIdentityRegistry(string sessionId)
        {
            if (String.IsNullOrWhiteSpace(sessionId)) throw new ArgumentException("Missing session identity.", "sessionId");
            this.sessionId = sessionId;
        }
        internal bool TryGet(object document, out DocumentIdentityRecord record)
        { return records.TryGetValue(document, out record); }
        internal DocumentIdentityRecord GetOrAdd(object document, string locator, string projectInformationUniqueId, string title)
        {
            if (document == null) throw new ArgumentNullException("document");
            DocumentIdentityRecord existing;
            if (records.TryGetValue(document, out existing)) return existing;
            int ordinal = checked(order.Count + 1);
            string normalized = NormalizeLocator(locator);
            string candidate = normalized == null ? null : Digest(Encode("BV.DocumentIdentity/2", normalized, projectInformationUniqueId ?? ""));
            string scope = candidate == null ? "d2-session-" + sessionId + "-" + ordinal.ToString(CultureInfo.InvariantCulture) : "d2-" + candidate;
            var record = new DocumentIdentityRecord { RuntimeOrdinal = ordinal, Title = title ?? "", CandidateHash = candidate,
                PathHash = normalized == null ? null : Digest(normalized),
                Stability = candidate == null ? "session-only-unsaved-or-missing-locator" : "path-sensitive-candidate-not-global-identity" };
            if (candidate != null)
            {
                List<DocumentIdentityRecord> same;
                if (!candidates.TryGetValue(candidate, out same)) { same = new List<DocumentIdentityRecord>(); candidates.Add(candidate, same); }
                if (same.Count != 0)
                {
                    record.AmbiguousCandidate = true; record.Stability = "ambiguous-candidate-session-disambiguated";
                    foreach (DocumentIdentityRecord prior in same) { prior.AmbiguousCandidate = true; prior.Stability = "ambiguous-candidate-no-cross-export-guarantee"; }
                }
                same.Add(record);
            }
            // Covers equal descriptors and a hypothetical digest collision.
            // Never alter an already-emitted scope or silently merge documents.
            if (!allocatedScopes.Add(scope))
            {
                scope += "-" + sessionId + "-" + ordinal.ToString(CultureInfo.InvariantCulture);
                if (!allocatedScopes.Add(scope)) throw new InvalidOperationException("Document scope allocation collision.");
            }
            record.Scope = scope; records.Add(document, record); order.Add(record); return record;
        }
        internal Dictionary<string, object> ToManifest()
        {
            var documents = new List<object>(); foreach (DocumentIdentityRecord record in order) documents.Add(record.ToManifest());
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "schema", "BV.DocumentIdentity/2" }, { "cacheIdentity", "Document.Equals/GetHashCode opened-document identity; never pathname, project UID, or hash alone" },
                { "scopeGuarantee", "distinct observed opened documents have distinct scopes within this package; equal native-document wrappers reuse the same scope" },
                { "persistentGuidApi", "not-used; GetFingerprintGUID absent from reviewed 2015-2026 APIs; DocumentVersion GUID is revision-sensitive" },
                { "stabilityBoundary", "Saved locator normalization is path-sensitive: rename/move changes candidate. Unsaved documents and duplicate descriptors have no cross-export identity guarantee. Same-path distinct opened documents are never merged." },
                { "locatorPrivacy", "Raw filesystem paths are not included; manifest stores hashes and document display name." },
                { "documents", documents }
            };
        }
        private static string NormalizeLocator(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return null;
            string trimmed = value.Trim();
            try
            {
                if (Path.IsPathRooted(trimmed)) return "windows-path:" + Path.GetFullPath(trimmed).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
            }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
            catch (PathTooLongException) { }
            // Cloud/server locators remain opaque; case/alias differences can
            // conservatively split identity but cannot combine cache values.
            return "opaque-locator:" + trimmed;
        }
        private static string Encode(params string[] parts)
        {
            var result = new StringBuilder();
            foreach (string part in parts) result.Append(part.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(part);
            return result.ToString();
        }
        private static string Digest(string value)
        {
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "").ToLowerInvariant();
        }
    }
}
