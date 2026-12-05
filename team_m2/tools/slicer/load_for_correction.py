# UNTESTED: written without access to 3D Slicer. Run inside Slicer's Python console (View > Python Console):
#   exec(open(r"C:/path/to/tools/slicer/load_for_correction.py").read())
# Edit the three paths below first. Loads the CT and the AI masks as ONE segmentation with named segments.
import os, slicer
CT = r"studies/STUDY-ID/processed/ct_volume.nii.gz"          # the processed CT from Member 1
MASK_DIR = r"totalseg_out"                                      # kidney_left.nii.gz, kidney_right.nii.gz from tools/segment_kidneys.py
NAMES = ["kidney_left", "kidney_right"]                         # add stone_01... only if you have stone masks

ct = slicer.util.loadVolume(CT)                                 # do NOT apply any transform to it
seg = slicer.mrmlScene.AddNewNodeByClass("vtkMRMLSegmentationNode", "AI_masks")
seg.SetReferenceImageGeometryParameterFromVolumeNode(ct)
logic = slicer.modules.segmentations.logic()
for name in NAMES:
    ok, lab = slicer.util.loadLabelVolume(os.path.join(MASK_DIR, name + ".nii.gz"), returnNode=True)
    before = seg.GetSegmentation().GetNumberOfSegments()
    logic.ImportLabelmapToSegmentationNode(lab, seg)
    sid = seg.GetSegmentation().GetNthSegmentID(before)         # the segment just imported
    seg.GetSegmentation().GetSegment(sid).SetName(name)         # names MUST match the structure ids
    slicer.mrmlScene.RemoveNode(lab)
slicer.util.setSliceViewerLayers(background=ct)
print("Loaded. Now open Segment Editor, pick AI_masks and the CT as source volume, and correct on axial, coronal AND sagittal views.")
