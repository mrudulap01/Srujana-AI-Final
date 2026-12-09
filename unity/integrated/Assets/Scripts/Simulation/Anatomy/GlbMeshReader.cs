using System;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SurgiTwin.Simulation.Anatomy
{
    /// <summary>
    /// Minimal reader for plain single-mesh GLB files (float POSITION, 8/16/32-bit indices, no compression).
    /// Applies the axis flip from the centerlines contract and reverses the triangle winding when the
    /// flip mirrors the model, so surfaces still face outward in Unity.
    /// </summary>
    public static class GlbMeshReader
    {
        public static Mesh Read(byte[] data, string meshName, Vector3 axisFlip)
        {
            if (data == null || data.Length < 28) throw new FormatException("GLB file is too small.");
            if (BitConverter.ToUInt32(data, 0) != 0x46546C67u) throw new FormatException("Not a GLB file (missing 'glTF' header).");
            if (BitConverter.ToUInt32(data, 4) != 2u) throw new NotSupportedException("Only GLB version 2 is supported.");

            string json = null;
            int binStart = -1;
            int off = 12;
            while (off + 8 <= data.Length)
            {
                int clen = (int)BitConverter.ToUInt32(data, off);
                uint ctype = BitConverter.ToUInt32(data, off + 4);
                int cstart = off + 8;
                if (clen < 0 || (long)cstart + clen > data.Length) throw new FormatException("Corrupt GLB chunk.");
                if (ctype == 0x4E4F534Au && json == null) json = Encoding.UTF8.GetString(data, cstart, clen);
                else if (ctype == 0x004E4942u && binStart < 0) binStart = cstart;
                off = cstart + clen;
            }
            if (json == null || binStart < 0) throw new FormatException("GLB has no JSON or BIN chunk.");

            JObject g = JObject.Parse(json);
            if (g["extensionsRequired"] != null)
                throw new NotSupportedException("GLB needs extensions (" + g["extensionsRequired"] + "), e.g. compression. Not supported.");

            JArray meshes = g["meshes"] as JArray;
            if (meshes == null || meshes.Count == 0) throw new FormatException("GLB contains no mesh.");
            JArray prims = meshes[0]["primitives"] as JArray;
            if (prims == null || prims.Count == 0) throw new FormatException("GLB mesh has no primitives.");
            JToken prim = prims[0];
            if (prim["mode"] != null && (int)prim["mode"] != 4) throw new NotSupportedException("Only triangle meshes are supported.");

            JToken attrs = prim["attributes"];
            if (attrs == null || attrs["POSITION"] == null) throw new FormatException("GLB mesh has no POSITION attribute.");

            // ---- positions ----
            int count, comp, start, stride;
            string type;
            ReadAccessor(g, (int)attrs["POSITION"], out count, out comp, out type, out start, out stride);
            if (comp != 5126 || type != "VEC3") throw new NotSupportedException("POSITION must be float VEC3.");
            int pstride = stride > 0 ? stride : 12;
            if ((long)binStart + start + (long)(count - 1) * pstride + 12 > data.Length)
                throw new FormatException("GLB position data runs past the end of the file.");

            var verts = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                int o = binStart + start + i * pstride;
                verts[i] = new Vector3(BitConverter.ToSingle(data, o) * axisFlip.x,
                                       BitConverter.ToSingle(data, o + 4) * axisFlip.y,
                                       BitConverter.ToSingle(data, o + 8) * axisFlip.z);
            }

            // ---- indices ----
            int[] idx;
            if (prim["indices"] != null)
            {
                int icount, icomp, istart, istride;
                string itype;
                ReadAccessor(g, (int)prim["indices"], out icount, out icomp, out itype, out istart, out istride);
                if (itype != "SCALAR") throw new NotSupportedException("Indices must be SCALAR.");
                int es = icomp == 5125 ? 4 : (icomp == 5123 ? 2 : (icomp == 5121 ? 1 : 0));
                if (es == 0) throw new NotSupportedException("Unsupported index type " + icomp + ".");
                int st = istride > 0 ? istride : es;
                if ((long)binStart + istart + (long)(icount - 1) * st + es > data.Length)
                    throw new FormatException("GLB index data runs past the end of the file.");

                idx = new int[icount];
                for (int k = 0; k < icount; k++)
                {
                    int o = binStart + istart + k * st;
                    idx[k] = es == 4 ? (int)BitConverter.ToUInt32(data, o)
                           : es == 2 ? BitConverter.ToUInt16(data, o)
                           : data[o];
                }
            }
            else
            {
                idx = new int[count];
                for (int k = 0; k < count; k++) idx[k] = k;
            }

            if (idx.Length % 3 != 0) throw new FormatException("Index count is not a multiple of 3.");
            for (int k = 0; k < idx.Length; k++)
                if (idx[k] < 0 || idx[k] >= count) throw new FormatException("Index out of range in GLB.");

            bool mirrored = axisFlip.x * axisFlip.y * axisFlip.z < 0f;
            if (mirrored)
                for (int t = 0; t < idx.Length; t += 3)
                {
                    int tmp = idx[t + 1];
                    idx[t + 1] = idx[t + 2];
                    idx[t + 2] = tmp;
                }

            var mesh = new Mesh { name = meshName };
            if (count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetTriangles(idx, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        static void ReadAccessor(JObject g, int index, out int count, out int comp, out string type, out int start, out int stride)
        {
            JArray accs = g["accessors"] as JArray;
            JArray bvs = g["bufferViews"] as JArray;
            if (accs == null || bvs == null || index < 0 || index >= accs.Count)
                throw new FormatException("GLB accessor " + index + " not found.");

            JToken acc = accs[index];
            if (acc["sparse"] != null) throw new NotSupportedException("Sparse accessors are not supported.");
            if (acc["bufferView"] == null) throw new NotSupportedException("Accessor without bufferView is not supported.");

            count = (int)acc["count"];
            comp = (int)acc["componentType"];
            type = (string)acc["type"];
            int accOff = acc["byteOffset"] != null ? (int)acc["byteOffset"] : 0;

            JToken bv = bvs[(int)acc["bufferView"]];
            if (bv["buffer"] != null && (int)bv["buffer"] != 0)
                throw new NotSupportedException("Only the embedded GLB buffer is supported.");
            int bvOff = bv["byteOffset"] != null ? (int)bv["byteOffset"] : 0;
            stride = bv["byteStride"] != null ? (int)bv["byteStride"] : 0;
            start = bvOff + accOff;
        }

        /// <summary>Mesh volume in mm^3 (positive for a closed, outward-facing mesh).</summary>
        public static double VolumeMm3(Mesh m)
        {
            Vector3[] v = m.vertices;
            int[] t = m.triangles;
            double sum = 0.0;
            for (int i = 0; i < t.Length; i += 3)
            {
                Vector3 a = v[t[i]], b = v[t[i + 1]], c = v[t[i + 2]];
                double cx = (double)b.y * c.z - (double)b.z * c.y;
                double cy = (double)b.z * c.x - (double)b.x * c.z;
                double cz = (double)b.x * c.y - (double)b.y * c.x;
                sum += a.x * cx + a.y * cy + a.z * cz;
            }
            return sum / 6.0 * 1e9;
        }
    }
}