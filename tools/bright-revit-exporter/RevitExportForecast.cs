// Copyright 2026 BRIGHT VISION. SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Autodesk.Revit.DB;
using BrightVision.Export;

namespace BrightVision.Revit
{
    // Detached values only. Capturing these values must run on the Revit API
    // thread; the progress window must never acquire a Document or collector.
    internal sealed class RevitForecastProbe
    {
        internal long HostCandidates = -1;
        internal long LinkedCandidates;
        internal bool HasLinks, IncompleteLinks;
        internal string Summary, FailureReason;
        internal long CandidateElements
        {
            get
            {
                // Partial link counts cannot establish a total estimate.
                if (HostCandidates < 0 || IncompleteLinks) return -1;
                return HostCandidates + LinkedCandidates;
            }
        }
    }

    internal static class RevitExportForecast
    {
        private sealed class SessionIdentity { internal readonly string Value = Guid.NewGuid().ToString("N"); }
        // Weak/reference identity may split equal managed wrappers, but cannot
        // merge two different unsaved models or keep a closed document alive.
        private static readonly ConditionalWeakTable<Document, SessionIdentity> UnsavedIdentities = new ConditionalWeakTable<Document, SessionIdentity>();
        private static readonly string ProcessSession = Guid.NewGuid().ToString("N");

        private sealed class LinkTotal
        {
            internal long Candidates, Unloaded;
        }
        private sealed class ProbeFailure : Exception
        {
            internal ProbeFailure(string message) : base(message) { }
        }
        // Keep native enumerators on the calling Revit API thread. The explicit
        // stack avoids recursion limits for deeply nested but valid link graphs.
        private sealed class LinkFrame : IDisposable
        {
            internal readonly Document Document;
            internal readonly FilteredElementCollector Collector;
            internal readonly IEnumerator Links;
            internal readonly LinkTotal Total;
            internal LinkFrame(Document document, ElementId viewId, long candidates)
            {
                Document = document; Total = new LinkTotal { Candidates = candidates };
                Collector = viewId == null ? new FilteredElementCollector(document) : new FilteredElementCollector(document, viewId);
                try { Links = ((IEnumerable)Collector.OfClass(typeof(RevitLinkInstance))).GetEnumerator(); }
                catch { Collector.Dispose(); throw; }
            }
            public void Dispose()
            {
                try { var disposable = Links as IDisposable; if (disposable != null) disposable.Dispose(); }
                finally { Collector.Dispose(); }
            }
        }

        internal static RevitForecastProbe Capture(Document document, View3D view)
        {
            var result = new RevitForecastProbe();
            string operation = "检查所选视图";
            try
            {
                if (document == null || !document.IsValidObject || view == null || !view.IsValidObject
                    || view.IsTemplate || view.Document == null || !view.Document.Equals(document))
                {
                    result.FailureReason = "所选视图不可统计；请重新选择当前工程中的非模板三维视图。";
                    result.Summary = result.FailureReason;
                    return result;
                }
                operation = "统计当前视图候选构件";
                using (var collector = new FilteredElementCollector(document, view.Id))
                    result.HostCandidates = collector.WhereElementIsNotElementType().GetElementCount();
                CheckCount(result.HostCandidates);
                operation = "统计已载入链接";
                long unloaded = VisitLinks(document, view.Id, result);
                result.Summary = "当前视图候选 " + result.HostCandidates.ToString("N0", CultureInfo.CurrentCulture) + " 项";
                if (result.HasLinks)
                    result.Summary += "，链接候选 " + result.LinkedCandidates.ToString("N0", CultureInfo.CurrentCulture) + " 项（按已载入链接文档全量粗计，含重复放置）";
                if (unloaded > 0)
                    result.Summary += "；跳过 " + unloaded.ToString(CultureInfo.CurrentCulture) + " 个未载入链接（含重复放置）";
                result.Summary += "。候选数不等于最终导出构件数，复杂曲面、链接可见性和磁盘速度会影响耗时。";
            }
            catch (Exception error)
            {
                if (operation == "统计已载入链接") result.IncompleteLinks = true;
                else result.HostCandidates = -1;
                result.FailureReason = error is ProbeFailure ? error.Message
                    : operation + "失败（" + error.GetType().Name + "）：" + error.Message;
                result.Summary = result.FailureReason + " 预计总耗时暂不可用；不影响正常导出。";
            }
            return result;
        }

        private static void CheckCount(long count)
        {
            if (count < 0) throw new ProbeFailure("Revit 返回了无效候选数量，无法确定完整候选总量。");
            if (count > ExportForecast.MaximumCandidateElements)
                throw new ProbeFailure("候选构件总量超过当前预估范围（" + ExportForecast.MaximumCandidateElements.ToString("N0", CultureInfo.CurrentCulture) + " 项）。");
        }
        private static void AddTotal(LinkTotal target, LinkTotal addition)
        {
            CheckCount(addition.Candidates);
            if (target.Candidates > ExportForecast.MaximumCandidateElements - addition.Candidates)
                throw new ProbeFailure("候选构件总量超过当前预估范围（" + ExportForecast.MaximumCandidateElements.ToString("N0", CultureInfo.CurrentCulture) + " 项）。");
            target.Candidates += addition.Candidates;
            target.Unloaded = checked(target.Unloaded + addition.Unloaded);
        }
        private static long VisitLinks(Document document, ElementId viewId, RevitForecastProbe result)
        {
            // Native Document equality identifies aliases of the same open
            // model. Cache complete subtree totals, not just local counts:
            // shared/nested models are traversed once and weighted per placement.
            var completed = new Dictionary<Document, LinkTotal>();
            var path = new HashSet<Document>();
            var stack = new Stack<LinkFrame>();
            LinkFrame host = null;
            try
            {
                host = new LinkFrame(document, viewId, result.HostCandidates);
                stack.Push(host); path.Add(document);
                while (stack.Count != 0)
                {
                    LinkFrame frame = stack.Peek();
                    if (!frame.Links.MoveNext())
                    {
                        stack.Pop(); path.Remove(frame.Document); frame.Dispose();
                        if (stack.Count != 0) { completed.Add(frame.Document, frame.Total); AddTotal(stack.Peek().Total, frame.Total); }
                        continue;
                    }
                    result.HasLinks = true;
                    var link = frame.Links.Current as RevitLinkInstance;
                    if (link == null || !link.IsValidObject) throw new ProbeFailure("链接实例不可读取，无法确定完整候选总量。");
                    Document linked = link.GetLinkDocument();
                    if (linked == null) { frame.Total.Unloaded = checked(frame.Total.Unloaded + 1); continue; }
                    if (!linked.IsValidObject) throw new ProbeFailure("已载入链接文档无效，无法确定完整候选总量。");
                    if (path.Contains(linked)) throw new ProbeFailure("检测到循环链接，无法确定完整候选总量。");
                    LinkTotal cached;
                    if (completed.TryGetValue(linked, out cached)) { AddTotal(frame.Total, cached); continue; }
                    long count;
                    using (var contents = new FilteredElementCollector(linked)) count = contents.WhereElementIsNotElementType().GetElementCount();
                    CheckCount(count);
                    var child = new LinkFrame(linked, null, count);
                    stack.Push(child); path.Add(linked);
                }
                return host.Total.Unloaded;
            }
            finally
            {
                if (host != null) result.LinkedCandidates = host.Total.Candidates - result.HostCandidates;
                while (stack.Count != 0) { try { stack.Pop().Dispose(); } catch (Exception) { } }
            }
        }

        internal static ExportForecastRequest CreateRequest(Document document, ExportOptions options, RevitForecastProbe probe)
        {
            var request = new ExportForecastRequest { CandidateElements = -1 };
            if (options == null || probe == null) return request;
            request.UnavailableReason = probe.FailureReason;
            request.CandidateElements = probe.CandidateElements;
            request.DrawingCount = options.Include2DViews && options.Views2D != null ? options.Views2D.Count : 0;
            request.HasLinks = probe.HasLinks; request.IncompleteLinks = probe.IncompleteLinks;
            request.IncludeTextures = options.IncludeTextures; request.ExportScv = options.ExportScv;
            request.OptimizeMeshes = options.OptimizeMeshes; request.ReuseInstances = options.ReuseInstances;
            request.BinaryGeometry = options.BinaryGeometry; request.FastCompression = options.FastCompression;
            request.TessellationLevel = options.TessellationLevel ?? 0;
            try
            {
                var key = new StringBuilder();
                Add(key, "BV.ExportForecast.Profile/1");
                // Full exports can continue to use their existing calibrated history.
                if (!options.FullEngineeringProperties) Add(key, "visible-properties");
                if (options.ScvOnly) Add(key, options.StoreTemporaryPackage ? "scv-store" : "scv-only");
                Add(key, ModelIdentity(document));
                Add(key, document.Application.VersionNumber);
                Add(key, options.View == null ? "" : options.View.UniqueId);
                Add(key, Flag(options.IncludeTextures)); Add(key, Flag(options.ExportScv));
                Add(key, Flag(options.OptimizeMeshes)); Add(key, Flag(options.ReuseInstances));
                Add(key, Flag(options.BinaryGeometry)); Add(key, Flag(options.FastCompression));
                Add(key, Flag(options.IncludeSystemTree)); Add(key, Flag(options.IncludeSpaceTree));
                Add(key, Flag(options.IncludeDisciplineTree)); Add(key, Flag(options.IncludeCadLinks));
                Add(key, Flag(options.IncludeGrids)); Add(key, Flag(options.Include2DViews));
                Add(key, request.TessellationLevel.ToString(CultureInfo.InvariantCulture));
                Add(key, options.MaximumZipBytes.HasValue ? options.MaximumZipBytes.Value.ToString(CultureInfo.InvariantCulture) : "auto");
                Add(key, options.MaximumUncompressedBytes.HasValue ? options.MaximumUncompressedBytes.Value.ToString(CultureInfo.InvariantCulture) : "auto");
                Add(key, Flag(probe.HasLinks)); Add(key, Flag(probe.IncompleteLinks));
                var drawings = new List<string>();
                if (options.Include2DViews && options.Views2D != null)
                    foreach (ElementId id in options.Views2D) if (id != null) drawings.Add(id.ToString());
                drawings.Sort(StringComparer.Ordinal);
                foreach (string drawing in drawings) Add(key, drawing);
                using (SHA256 sha = SHA256.Create())
                    request.ProfileKey = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key.ToString()))).Replace("-", "").ToLowerInvariant();
            }
            catch (Exception)
            {
                // An unavailable model identity must not reuse another model's
                // history. A fresh valid hash keeps the coarse estimate usable.
                request.ProfileKey = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
            }
            return request;
        }

        private static string ModelIdentity(Document document)
        {
            if (document == null || !document.IsValidObject) throw new InvalidOperationException("Document is unavailable.");
            string locator = document.PathName;
            if (String.IsNullOrWhiteSpace(locator))
                return "session:" + ProcessSession + ":" + UnsavedIdentities.GetValue(document, delegate(Document _) { return new SessionIdentity(); }).Value;
            locator = locator.Trim();
            try { if (System.IO.Path.IsPathRooted(locator)) locator = System.IO.Path.GetFullPath(locator).TrimEnd('\\', '/').ToUpperInvariant(); }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
            catch (PathTooLongException) { }
            string project = "";
            try { if (document.ProjectInformation != null) project = document.ProjectInformation.UniqueId ?? ""; }
            catch (Exception) { }
            var identity = new StringBuilder(); Add(identity, "saved"); Add(identity, locator); Add(identity, project);
            return identity.ToString();
        }
        private static string Flag(bool value) { return value ? "1" : "0"; }
        private static void Add(StringBuilder builder, string value)
        {
            value = value ?? "";
            builder.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
        }
    }
}
