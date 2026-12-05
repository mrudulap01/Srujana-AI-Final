# UNTESTED: written without access to 3D Slicer. Run inside Slicer's Python console after correcting:
#   exec(open(r"C:/path/to/tools/slicer/export_segments_for_pipeline.py").read())
# Exports each segment as a binary NIfTI named <segment name>.nii.gz ON THE CT GRID (same shape and affine).
import os, slicer, vtk
OUT = r"corrected_masks"
SEG_NAME, CT_NAME = "AI_masks", "ct_volume"                      # node names in your scene
os.makedirs(OUT, exist_ok=True)
seg = slicer.util.getNode(SEG_NAME); ct = slicer.util.getNode(CT_NAME)
logic = slicer.modules.segmentations.logic(); s = seg.GetSegmentation()
for i in range(s.GetNumberOfSegments()):
    sid = s.GetNthSegmentID(i); name = s.GetSegment(sid).GetName()
    if name.startswith("uncertain"):                            # ambiguous calcifications are NOT exported as stones
        continue
    lab = slicer.mrmlScene.AddNewNodeByClass("vtkMRMLLabelMapVolumeNode", name)
    ids = vtk.vtkStringArray(); ids.InsertNextValue(sid)
    logic.ExportSegmentsToLabelmapNode(seg, ids, lab, ct)       # reference volume = the CT, so the grid matches
    slicer.util.saveNode(lab, os.path.join(OUT, name + ".nii.gz"))
    slicer.mrmlScene.RemoveNode(lab)
    print("exported", name)
print("Next: python tools/apply_corrections.py ... (it verifies shape and affine against the CT)")
