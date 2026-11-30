using System;
using System.Runtime.ExceptionServices;
using Autodesk.Revit.DB;

namespace BrightVision.Revit
{
    // CustomExporter can handle a context exception internally. Retain the first
    // failure outside the native call, and reject packaging after Export returns.
    // No delegate allocation on the per-mesh path; no API calls after failure.
    internal sealed class ExportContextGuard : IExportContext
    {
        private readonly IExportContext inner;
        private ExceptionDispatchInfo failure;
        internal ExportContextGuard(IExportContext inner)
        { if (inner == null) throw new ArgumentNullException("inner"); this.inner = inner; }
        private void Remember(Exception error)
        { if (failure == null) failure = ExceptionDispatchInfo.Capture(error); }
        internal void ThrowIfFailed() { if (failure != null) failure.Throw(); }
        public bool Start()
        { ThrowIfFailed(); try { return inner.Start(); } catch (Exception error) { Remember(error); throw; } }
        public void Finish()
        { if (failure != null) return; try { inner.Finish(); } catch (Exception error) { Remember(error); throw; } }
        public bool IsCanceled()
        { if (failure != null) return true; try { return inner.IsCanceled(); } catch (Exception error) { Remember(error); throw; } }
        public RenderNodeAction OnViewBegin(ViewNode node)
        { ThrowIfFailed(); try { return inner.OnViewBegin(node); } catch (Exception error) { Remember(error); throw; } }
        public void OnViewEnd(ElementId id)
        { ThrowIfFailed(); try { inner.OnViewEnd(id); } catch (Exception error) { Remember(error); throw; } }
        public RenderNodeAction OnElementBegin(ElementId id)
        { ThrowIfFailed(); try { return inner.OnElementBegin(id); } catch (Exception error) { Remember(error); throw; } }
        public void OnElementEnd(ElementId id)
        { ThrowIfFailed(); try { inner.OnElementEnd(id); } catch (Exception error) { Remember(error); throw; } }
        public RenderNodeAction OnInstanceBegin(InstanceNode node)
        { ThrowIfFailed(); try { return inner.OnInstanceBegin(node); } catch (Exception error) { Remember(error); throw; } }
        public void OnInstanceEnd(InstanceNode node)
        { ThrowIfFailed(); try { inner.OnInstanceEnd(node); } catch (Exception error) { Remember(error); throw; } }
        public RenderNodeAction OnLinkBegin(LinkNode node)
        { ThrowIfFailed(); try { return inner.OnLinkBegin(node); } catch (Exception error) { Remember(error); throw; } }
        public void OnLinkEnd(LinkNode node)
        { ThrowIfFailed(); try { inner.OnLinkEnd(node); } catch (Exception error) { Remember(error); throw; } }
        public RenderNodeAction OnFaceBegin(FaceNode node)
        { ThrowIfFailed(); try { return inner.OnFaceBegin(node); } catch (Exception error) { Remember(error); throw; } }
        public void OnFaceEnd(FaceNode node)
        { ThrowIfFailed(); try { inner.OnFaceEnd(node); } catch (Exception error) { Remember(error); throw; } }
        public void OnMaterial(MaterialNode node)
        { ThrowIfFailed(); try { inner.OnMaterial(node); } catch (Exception error) { Remember(error); throw; } }
        public void OnPolymesh(PolymeshTopology mesh)
        { ThrowIfFailed(); try { inner.OnPolymesh(mesh); } catch (Exception error) { Remember(error); throw; } }
        public void OnRPC(RPCNode node)
        { ThrowIfFailed(); try { inner.OnRPC(node); } catch (Exception error) { Remember(error); throw; } }
        public void OnLight(LightNode node)
        { ThrowIfFailed(); try { inner.OnLight(node); } catch (Exception error) { Remember(error); throw; } }
#if REVIT_2015 || REVIT_2016
        public void OnDaylightPortal(DaylightPortalNode node)
        { ThrowIfFailed(); try { inner.OnDaylightPortal(node); } catch (Exception error) { Remember(error); throw; } }
#endif
    }
}
