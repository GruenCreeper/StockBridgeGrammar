using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using Grasshopper.Kernel;

// Source-under-test types and only the built-in parameters used by a test are
// registered in this headless process. No installed GHA or user canvas changes.
internal sealed class TestDocumentProxyScope : IDisposable
{
    private readonly IDictionary proxies;
    private readonly Dictionary<Guid, object> previous;
    internal TestDocumentProxyScope(params IGH_DocumentObject[] objects)
    {
        var server = Grasshopper.Instances.ComponentServer;
        var proxyType = typeof(GH_Component).Assembly.GetType("Grasshopper.Kernel.GH_CompiledObjectProxy");
        var constructor = proxyType.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Single(c => c.GetParameters().Length == 2);
        var info = new TestInfo();
        var assemblies = (IEnumerable<GH_AssemblyInfo>)server.GetType().GetField("_assemblies", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(server);
        if (!assemblies.Any(a => a.Id == info.Id)) server.AddProxyLibraryInfo(info);
        proxies = (IDictionary)server.GetType().GetField("_proxies", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(server);
        previous = objects.ToDictionary(o => o.ComponentGuid, o => proxies.Contains(o.ComponentGuid) ? proxies[o.ComponentGuid] : null);
        foreach (var obj in objects) proxies[obj.ComponentGuid] = constructor.Invoke(new object[] { obj, info });
    }
    public void Dispose()
    {
        foreach (var entry in previous)
            if (entry.Value != null) proxies[entry.Key] = entry.Value; else proxies.Remove(entry.Key);
    }
    private sealed class TestInfo : GH_AssemblyInfo
    {
        public override string Name => "PooledStockIntegration";
        public override Guid Id => new Guid("d94ebf74-947d-4d70-8986-a209e37c8f48");
        public override string Description => "Component archive regression";
        public override string AuthorName => "Tests";
        public override string AuthorContact => "";
        public override Bitmap Icon => null;
    }
}
