using System;
using System.IO;
using Autodesk.Revit.DB;
using BrightVision.Export;
using BrightVision.Revit;

internal static class ExportContextGuardFixture
{
    private static int assertions;
    private static void Check(bool condition, string message) { assertions++; if (!condition) throw new Exception(message); }
    private static void SameFailure(Action action, Exception expected)
    {
        try { action(); }
        catch (Exception actual) { Check(Object.ReferenceEquals(actual, expected), "First exception identity was not preserved."); Check(actual.StackTrace.Contains("ProbeContext"), "Original context stack was lost."); return; }
        throw new Exception("Expected the remembered callback failure.");
    }

    private sealed class ProbeContext : IExportContext
    {
        internal int Calls;
        internal string FailAt;
        internal Exception Failure = new IOException("FIRST CALLBACK FAILURE");
        internal bool Cancel;
        internal void Hit(string callback) { Calls++; if (callback == FailAt) throw Failure; }
        public bool Start() { Hit("Start"); return true; }
        public void Finish() { Hit("Finish"); }
        public bool IsCanceled() { Hit("IsCanceled"); return Cancel; }
        public RenderNodeAction OnViewBegin(ViewNode n) { Hit("OnViewBegin"); return RenderNodeAction.Skip; }
        public void OnViewEnd(ElementId n) { Hit("OnViewEnd"); }
        public RenderNodeAction OnElementBegin(ElementId n) { Hit("OnElementBegin"); return RenderNodeAction.Skip; }
        public void OnElementEnd(ElementId n) { Hit("OnElementEnd"); }
        public RenderNodeAction OnInstanceBegin(InstanceNode n) { Hit("OnInstanceBegin"); return RenderNodeAction.Skip; }
        public void OnInstanceEnd(InstanceNode n) { Hit("OnInstanceEnd"); }
        public RenderNodeAction OnLinkBegin(LinkNode n) { Hit("OnLinkBegin"); return RenderNodeAction.Skip; }
        public void OnLinkEnd(LinkNode n) { Hit("OnLinkEnd"); }
        public RenderNodeAction OnFaceBegin(FaceNode n) { Hit("OnFaceBegin"); return RenderNodeAction.Skip; }
        public void OnFaceEnd(FaceNode n) { Hit("OnFaceEnd"); }
        public void OnMaterial(MaterialNode n) { Hit("OnMaterial"); }
        public void OnPolymesh(PolymeshTopology n) { Hit("OnPolymesh"); }
        public void OnRPC(RPCNode n) { Hit("OnRPC"); }
        public void OnLight(LightNode n) { Hit("OnLight"); }
#if REVIT_2015 || REVIT_2016
        public void OnDaylightPortal(DaylightPortalNode n) { Hit("OnDaylightPortal"); }
#endif
    }

    private static void Exercise(Action<ExportContextGuard> callback, string name)
    {
        ProbeContext probe = new ProbeContext(); probe.FailAt = name;
        ExportContextGuard guard = new ExportContextGuard(probe);
        SameFailure(delegate { callback(guard); }, probe.Failure);
        int calls = probe.Calls;
        // Simulate a host swallowing the callback exception and attempting its
        // normal cleanup and further callbacks. No failed native object is read.
        Check(guard.IsCanceled(), "Failed context did not request cancellation.");
        guard.Finish();
        SameFailure(delegate { guard.OnPolymesh(null); }, probe.Failure);
        SameFailure(delegate { guard.OnElementEnd(null); }, probe.Failure);
        SameFailure(delegate { guard.OnViewBegin(null); }, probe.Failure);
        SameFailure(delegate { guard.ThrowIfFailed(); }, probe.Failure);
        Check(probe.Calls == calls, "Guard called the wrapped context after failure.");
    }

    private static int Main(string[] args)
    {
        try
        {
            Exercise(delegate(ExportContextGuard g) { g.Start(); }, "Start");
            Exercise(delegate(ExportContextGuard g) { g.Finish(); }, "Finish");
            Exercise(delegate(ExportContextGuard g) { g.IsCanceled(); }, "IsCanceled");
            Exercise(delegate(ExportContextGuard g) { g.OnViewBegin(null); }, "OnViewBegin");
            Exercise(delegate(ExportContextGuard g) { g.OnViewEnd(null); }, "OnViewEnd");
            Exercise(delegate(ExportContextGuard g) { g.OnElementBegin(null); }, "OnElementBegin");
            Exercise(delegate(ExportContextGuard g) { g.OnElementEnd(null); }, "OnElementEnd");
            Exercise(delegate(ExportContextGuard g) { g.OnInstanceBegin(null); }, "OnInstanceBegin");
            Exercise(delegate(ExportContextGuard g) { g.OnInstanceEnd(null); }, "OnInstanceEnd");
            Exercise(delegate(ExportContextGuard g) { g.OnLinkBegin(null); }, "OnLinkBegin");
            Exercise(delegate(ExportContextGuard g) { g.OnLinkEnd(null); }, "OnLinkEnd");
            Exercise(delegate(ExportContextGuard g) { g.OnFaceBegin(null); }, "OnFaceBegin");
            Exercise(delegate(ExportContextGuard g) { g.OnFaceEnd(null); }, "OnFaceEnd");
            Exercise(delegate(ExportContextGuard g) { g.OnMaterial(null); }, "OnMaterial");
            Exercise(delegate(ExportContextGuard g) { g.OnPolymesh(null); }, "OnPolymesh");
            Exercise(delegate(ExportContextGuard g) { g.OnRPC(null); }, "OnRPC");
            Exercise(delegate(ExportContextGuard g) { g.OnLight(null); }, "OnLight");
#if REVIT_2015 || REVIT_2016
            Exercise(delegate(ExportContextGuard g) { g.OnDaylightPortal(null); }, "OnDaylightPortal");
#endif
            ProbeContext normal = new ProbeContext(); ExportContextGuard pass = new ExportContextGuard(normal);
            Check(pass.Start(), "Start return changed.");
            Check(pass.OnViewBegin(null) == RenderNodeAction.Skip && pass.OnElementBegin(null) == RenderNodeAction.Skip && pass.OnInstanceBegin(null) == RenderNodeAction.Skip && pass.OnLinkBegin(null) == RenderNodeAction.Skip && pass.OnFaceBegin(null) == RenderNodeAction.Skip, "RenderNodeAction changed.");
            Check(!pass.IsCanceled(), "Normal context was cancelled."); normal.Cancel = true; Check(pass.IsCanceled(), "Cancellation flag was hidden.");
            pass.Finish(); pass.ThrowIfFailed();
            ProbeContext cancelled = new ProbeContext(); cancelled.FailAt = "OnPolymesh"; cancelled.Failure = new OperationCanceledException("cancelled in callback");
            ExportContextGuard cancelGuard = new ExportContextGuard(cancelled);
            SameFailure(delegate { cancelGuard.OnPolymesh(null); }, cancelled.Failure);
            SameFailure(delegate { cancelGuard.ThrowIfFailed(); }, cancelled.Failure);
            string target = Path.Combine(args[0], "guard-preserves-existing.zip"); File.WriteAllText(target, "ORIGINAL");
            using (PackageWriter writer = new PackageWriter(target))
            {
                string geometry = writer.AddGeometry(new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, new int[] { 0, 1, 2 }, new double[] { 0, 0, 1, 0, 0, 1, 0, 0, 1 }, new double[] { 0, 0, 1, 0, 0, 1 });
                string node = writer.AddNode(geometry, "default", PackageWriter.Identity(), 1);
                writer.AddComponent(PackageWriter.Fields("Id", "partial", "Nodes", new object[] { node }), "L1", 0, "test");
                ProbeContext failed = new ProbeContext(); failed.FailAt = "Finish"; ExportContextGuard final = new ExportContextGuard(failed);
                SameFailure(delegate { final.Finish(); }, failed.Failure);
                bool committed = false;
                try { final.ThrowIfFailed(); writer.Complete(PackageWriter.Fields()); committed = true; }
                catch (IOException error) { Check(Object.ReferenceEquals(error, failed.Failure), "Wrong commit guard failure."); }
                Check(!committed, "A swallowed Finish failure published a partial package.");
            }
            Check(File.ReadAllText(target) == "ORIGINAL", "Callback failure replaced a user's ZIP.");
            Check(Directory.GetFiles(args[0], ".guard-preserves-existing.zip.bright-*.tmp").Length == 0, "Callback failure left temporary ZIP data.");
            Console.WriteLine("PASS: " + assertions + " assertions; every callback preserves its first failure; no wrapped calls after failure; Finish failure blocks partial-package commit.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
