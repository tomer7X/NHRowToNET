using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using System.Collections.Generic;

namespace AutoCAD_Utils
{
    public class NHRowToNET
    {
        [CommandMethod("NHRowToNET")]
        public void Run()
        {
            var doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            var ed = doc.Editor;

            // ── 1. Select the NET block ───────────────────────────────────────
            var blockOpts = new PromptEntityOptions("\nSelect NET block: ");
            blockOpts.SetRejectMessage("\nMust be a block reference.");
            blockOpts.AddAllowedClass(typeof(BlockReference), true);
            var blockRes = ed.GetEntity(blockOpts);
            if (blockRes.Status != PromptStatus.OK) return;

            using (var tr = db.TransactionManager.StartTransaction())
            {
                var netBlock = tr.GetObject(blockRes.ObjectId, OpenMode.ForRead) as BlockReference;
                if (netBlock == null) { ed.WriteMessage("\nFailed to open block."); return; }

                // ── 2. Calculate dimensions ───────────────────────────────────
                var ext = netBlock.GeometricExtents;

                double netWidth = ext.MaxPoint.X - ext.MinPoint.X;
                double cellHeight = netWidth / 20.0;

                double originX = ext.MinPoint.X;
                double originY = ext.MaxPoint.Y;  // top-left

                ed.WriteMessage($"\n[NET] TopLeft=({originX:F2},{originY:F2})");
                ed.WriteMessage($"\n[NET] width={netWidth:F2}  cellHeight={cellHeight:F2}");

                // ── 3. Read ALL entities from model space once ────────────────
                var modelSpace = tr.GetObject(
                    db.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;

                var allEntities = new List<Entity>();
                foreach (ObjectId id in modelSpace)
                {
                    if (id == netBlock.ObjectId) continue;
                    var ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;
                    allEntities.Add(ent);
                }

                ed.WriteMessage($"\n[DB] Total entities in model space: {allEntities.Count}");

                // ── 4. PASS 1: for each virtual row, find matching objects ─────
                // An object belongs to virtual row N if its center X falls inside
                // [originX + (N+1)*netWidth,  originX + (N+2)*netWidth]
                // AND its center Y falls inside [originY - cellHeight, originY]

                var moveMap = new Dictionary<ObjectId, Vector3d>();

                int vRow = 0;

                while (true)
                {
                    double winMinX = originX + (vRow + 1) * netWidth;
                    double winMaxX = winMinX + netWidth;
                    double winMinY = originY - cellHeight;
                    double winMaxY = originY;

                    int count = 0;

                    foreach (var ent in allEntities)
                    {
                        if (moveMap.ContainsKey(ent.ObjectId)) continue;

                        Extents3d entExt;
                        try { entExt = ent.GeometricExtents; }
                        catch { continue; }  // some entities have no extents

                        double centerX = (entExt.MinPoint.X + entExt.MaxPoint.X) / 2.0;
                        double centerY = (entExt.MinPoint.Y + entExt.MaxPoint.Y) / 2.0;

                        bool inX = centerX >= winMinX && centerX < winMaxX;
                        bool inY = centerY >= winMinY && centerY <= winMaxY;

                        if (!inX || !inY) continue;

                        double dx = -(vRow + 1) * netWidth;
                        double dy = -(vRow + 1) * cellHeight;

                        moveMap[ent.ObjectId] = new Vector3d(dx, dy, 0);
                        count++;
                    }

                    ed.WriteMessage(
                        $"\n[vRow {vRow}] X=[{winMinX:F2},{winMaxX:F2}]" +
                        $"  Y=[{winMinY:F2},{winMaxY:F2}]  → {count} object(s)");

                    if (count == 0)
                    {
                        ed.WriteMessage($"\n[STOP] vRow {vRow} empty. Done.");
                        break;
                    }

                    vRow++;
                }

                ed.WriteMessage($"\n[MOVE] Total objects to move: {moveMap.Count}");

                // ── 5. PASS 2: apply all moves ────────────────────────────────
                int movedCount = 0;
                foreach (var kv in moveMap)
                {
                    var ent = tr.GetObject(kv.Key, OpenMode.ForWrite) as Entity;
                    if (ent == null) { ed.WriteMessage($"\n[WARN] Cannot open {kv.Key} for write."); continue; }
                    ent.TransformBy(Matrix3d.Displacement(kv.Value));
                    movedCount++;
                }

                tr.Commit();
                ed.WriteMessage($"\n[DONE] Moved {movedCount} object(s).");
            }
        }
    }
}