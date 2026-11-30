// Test-only shapes of the public export interface; never packaged with the add-in.
namespace Autodesk.Revit.DB
{
    public enum RenderNodeAction { Proceed, Skip }
    public class ViewNode { }
    public class ElementId { }
    public class InstanceNode { }
    public class LinkNode { }
    public class FaceNode { }
    public class MaterialNode { }
    public class PolymeshTopology { }
    public class RPCNode { }
    public class LightNode { }
    public class DaylightPortalNode { }
    public interface IExportContext
    {
        bool Start(); void Finish(); bool IsCanceled();
        RenderNodeAction OnViewBegin(ViewNode node); void OnViewEnd(ElementId id);
        RenderNodeAction OnElementBegin(ElementId id); void OnElementEnd(ElementId id);
        RenderNodeAction OnInstanceBegin(InstanceNode node); void OnInstanceEnd(InstanceNode node);
        RenderNodeAction OnLinkBegin(LinkNode node); void OnLinkEnd(LinkNode node);
        RenderNodeAction OnFaceBegin(FaceNode node); void OnFaceEnd(FaceNode node);
        void OnMaterial(MaterialNode node); void OnPolymesh(PolymeshTopology mesh); void OnRPC(RPCNode node); void OnLight(LightNode node);
#if REVIT_2015 || REVIT_2016
        void OnDaylightPortal(DaylightPortalNode node);
#endif
    }
}
