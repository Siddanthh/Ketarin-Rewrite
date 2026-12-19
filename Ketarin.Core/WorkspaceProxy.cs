using System.Net;
using System.Xml.Linq;

internal sealed record WorkspaceProxy(IWebProxy Proxy)
{
    internal static void Attach(XDocument document, IWebProxy? proxy)
    {
        document.RemoveAnnotations<WorkspaceProxy>();
        if (proxy is not null)
            document.AddAnnotation(new WorkspaceProxy(proxy));
    }
}
