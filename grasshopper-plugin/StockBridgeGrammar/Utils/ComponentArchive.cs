using System;
using System.Collections.Generic;
using System.Linq;
using GH_IO.Serialization;

namespace StockBridgeGrammar.Utils
{
    // Reorder serialized parameters by meaning before GH restores them. Keeping
    // each parameter's InstanceGuid also keeps its existing document wiring.
    public static class ComponentArchive
    {
        public static GH_LooseChunk Copy(GH_IReader reader)
        {
            var chunk = reader as GH_Chunk;
            if (chunk == null) throw new ArgumentException("Unsupported component archive reader.");
            var copy = new GH_LooseChunk("component");
            copy.CopyValuesFromChunk(chunk);
            return copy;
        }

        public static GH_Chunk Parameter(GH_IReader reader, bool input, int index) =>
            reader.FindChunk(input ? "param_input" : "param_output", index) as GH_Chunk;

        public static GH_LooseChunk Remap(GH_IReader reader, int[] inputOldIndices, int[] outputOldIndices = null)
        {
            var copy = Copy(reader);
            if (inputOldIndices != null) Rewrite(copy, true, inputOldIndices.Select(i => Parameter(reader, true, i)).ToArray());
            if (outputOldIndices != null) Rewrite(copy, false, outputOldIndices.Select(i => Parameter(reader, false, i)).ToArray());
            return copy;
        }

        public static void Rewrite(GH_Chunk archive, bool input, IList<GH_Chunk> parameters)
        {
            string name = input ? "param_input" : "param_output";
            var snapshots = parameters.Select(p => p == null ? null : Copy(p)).ToList();
            for (int i = 0; archive.ChunkExists(name, i); i++) archive.RemoveChunk(name, i);
            for (int i = 0; i < snapshots.Count; i++)
                if (snapshots[i] != null) ((GH_Chunk)archive.CreateChunk(name, i)).CopyValuesFromChunk(snapshots[i]);
        }

        public static bool HasData(GH_Chunk parameter)
        {
            if (parameter == null) return false;
            return (parameter.ItemExists("SourceCount") && parameter.GetInt32("SourceCount") > 0) || parameter.ChunkExists("PersistentData");
        }
    }
}
