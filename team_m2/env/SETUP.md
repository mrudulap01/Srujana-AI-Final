# Member 2 AI environment (PyTorch, MONAI, TotalSegmentator, VTK, PyVista, Trimesh)

Use a SEPARATE virtual environment (the project document asks for one). Python 3.10-3.12.

    python -m venv .venv-ai && source .venv-ai/bin/activate        # Windows: .venv-ai\Scripts\activate
    # 1) PyTorch FIRST. Pick the build for YOUR machine at https://pytorch.org/get-started/locally/
    pip install torch --index-url https://download.pytorch.org/whl/cpu        # no NVIDIA GPU
    #   or, with an NVIDIA GPU:  pip install torch --index-url https://download.pytorch.org/whl/cu124   (match your driver)
    # 2) everything else
    pip install monai TotalSegmentator nibabel numpy scipy scikit-image vtk pyvista trimesh jsonschema pytest networkx \
                SimpleITK pydicom matplotlib fast-simplification
    python env/check_env.py

`requirements-ai.pinned.txt` lists the exact versions that passed the test suite for this repository.
3D Slicer is a separate desktop application (https://download.slicer.org), not a pip package.

## Pitfalls we actually hit (and the fixes)
* `pip install torch` from PyPI on Linux pulls several GB of CUDA libraries. On a CPU-only or small-disk machine use the
  CPU index above. (In the 8 GB test sandbox the default install ran out of disk.)
* TotalSegmentator/nnU-Net start worker processes that RE-IMPORT the main script. Always call it from a real file with
  `if __name__ == "__main__":` (see tools/segment_kidneys.py). From stdin or an unguarded script it dies with
  "Background workers died" although RAM is fine.
* It needs roughly 1.5-3 GB RAM even for the 3 mm `--fast` model. On a 3 GB machine run nothing else at once; the same
  failure message appears when the OS kills a worker for lack of memory. Use `--threads 1`.
* First run downloads model weights from GitHub releases (internet needed, ~150-300 MB per model, cached in
  `~/.totalsegmentator`). Check the licence of every TotalSegmentator model you use before publishing results.
* The `--fast` (3 mm) model is for development. Use the full-resolution model for real results.
* `pkill -f TotalSegmentator` kills your own shell if its command line contains that word. Use the process id.
