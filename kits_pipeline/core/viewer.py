"""Plotly interactive 3D mesh and 2D MPR slice figure builders."""

from __future__ import annotations

from typing import Iterable, Mapping

import numpy as np
import plotly.graph_objects as go
from skimage import measure
import trimesh

from core.export import get_structure_color
from core.volume import SliceView


def _rgba_to_css(rgba: tuple[int, int, int, int], alpha_override: float | None = None) -> str:
    """Format an RGBA uint8 tuple as a Plotly CSS rgba(...) color string."""
    r, g, b, a = rgba
    alpha = float(a) / 255.0 if alpha_override is None else float(alpha_override)
    return f"rgba({r}, {g}, {b}, {alpha:.3f})"


def _rgba_to_hex(rgba: tuple[int, int, int, int]) -> str:
    """Format an RGBA uint8 tuple as a #RRGGBB hex color string."""
    r, g, b, _ = rgba
    return f"#{r:02X}{g:02X}{b:02X}"


def build_slice_figure(
    slice_view: SliceView,
    window_level: float = 40.0,
    window_width: float = 400.0,
    title: str | None = None,
    mask_slice: np.ndarray | None = None,
    mask_label_names: Mapping[int, str] | None = None,
    height: int = 380,
) -> go.Figure:
    """Build a dark-themed Plotly 2D slice figure with true physical mm proportions and optional mask overlay."""
    if window_width <= 0.0:
        raise ValueError(f"window_width must be positive, got {window_width}.")

    zmin = float(window_level - window_width / 2.0)
    zmax = float(window_level + window_width / 2.0)

    n_rows, n_cols = slice_view.image.shape
    row_sp, col_sp = slice_view.pixel_spacing_mm
    x_mm = np.arange(n_cols, dtype=np.float64) * col_sp
    y_mm = np.arange(n_rows, dtype=np.float64) * row_sp

    fig = go.Figure(
        data=go.Heatmap(
            z=slice_view.image,
            x=x_mm,
            y=y_mm,
            zmin=zmin,
            zmax=zmax,
            colorscale="Gray",
            showscale=False,
            hovertemplate="x: %{x:.1f} mm<br>y: %{y:.1f} mm<br>HU: %{z:.1f}<extra></extra>",
        )
    )

    if mask_slice is not None and mask_slice.shape == slice_view.image.shape:
        int_slice = np.rint(mask_slice).astype(np.int32)
        labels = [int(v) for v in np.unique(int_slice) if int(v) > 0]
        label_map = dict(mask_label_names) if mask_label_names is not None else {}
        for idx, lbl in enumerate(labels):
            binary = (int_slice == lbl).astype(np.float32)
            contours = measure.find_contours(binary, level=0.5)
            if not contours:
                continue
            name = label_map.get(lbl, f"label_{lbl}")
            rgba = get_structure_color(name, idx)
            xs: list[float | None] = []
            ys: list[float | None] = []
            for poly in contours:
                xs.extend((poly[:, 1] * col_sp).tolist())
                xs.append(None)
                ys.extend((poly[:, 0] * row_sp).tolist())
                ys.append(None)
            fig.add_trace(
                go.Scatter(
                    x=xs,
                    y=ys,
                    mode="lines",
                    name=name,
                    fill="toself",
                    fillcolor=_rgba_to_css(rgba, alpha_override=0.28),
                    line=dict(color=_rgba_to_hex(rgba), width=1.8),
                    hoverinfo="name",
                    showlegend=True,
                )
            )

    display_title = title or f"{slice_view.plane.capitalize()} (slice {slice_view.index})"
    fig.update_layout(
        title=dict(text=display_title, font=dict(color="#22D3EE", size=14), x=0.02),
        paper_bgcolor="#0A1128",
        plot_bgcolor="#050914",
        font=dict(color="#FFFFFF", size=11),
        margin=dict(l=45, r=12, t=36, b=40),
        height=height,
        legend=dict(
            orientation="h",
            yanchor="bottom",
            y=1.02,
            xanchor="right",
            x=1.0,
            bgcolor="rgba(10, 17, 40, 0.75)",
            font=dict(size=10, color="#FFFFFF"),
        ),
        xaxis=dict(
            title=slice_view.axis_labels[0],
            showgrid=False,
            zeroline=False,
            color="#94A3B8",
        ),
        yaxis=dict(
            title=slice_view.axis_labels[1],
            scaleanchor="x",
            scaleratio=1.0,
            autorange="reversed",
            showgrid=False,
            zeroline=False,
            color="#94A3B8",
        ),
    )
    return fig


def build_3d_meshes_figure(
    meshes_dict: Mapping[str, trimesh.Trimesh],
    visible_structures: Iterable[str] | None = None,
    opacity: float = 0.85,
    camera_reset_id: int = 0,
    title: str = "3D Anatomical Reconstruction (LPS, mm)",
) -> go.Figure:
    """Build an interactive Plotly Mesh3d figure with metric axes (aspectmode='data')."""
    fig = go.Figure()
    visible_set = set(visible_structures) if visible_structures is not None else None

    for idx, (name, mesh) in enumerate(meshes_dict.items()):
        verts = np.asarray(mesh.vertices, dtype=np.float64)
        faces = np.asarray(mesh.faces, dtype=np.int32)
        if len(verts) == 0 or len(faces) == 0:
            continue

        rgba = get_structure_color(name, idx)
        hex_color = _rgba_to_hex(rgba)
        is_vis: bool | str = True if (visible_set is None or name in visible_set) else "legendonly"

        fig.add_trace(
            go.Mesh3d(
                x=verts[:, 0],
                y=verts[:, 1],
                z=verts[:, 2],
                i=faces[:, 0],
                j=faces[:, 1],
                k=faces[:, 2],
                name=name,
                color=hex_color,
                opacity=float(opacity),
                flatshading=False,
                showlegend=True,
                visible=is_vis,
                lighting=dict(ambient=0.45, diffuse=0.80, specular=0.35, roughness=0.45, fresnel=0.20),
                lightposition=dict(x=250, y=-300, z=400),
                hovertemplate=(
                    f"<b>{name}</b><br>"
                    "X: %{x:.1f} mm<br>Y: %{y:.1f} mm<br>Z: %{z:.1f} mm<extra></extra>"
                ),
            )
        )

    axis_style = dict(
        backgroundcolor="#050914",
        gridcolor="#1E2D5A",
        zerolinecolor="#1F6FEB",
        showbackground=True,
        color="#CBD5E1",
    )

    fig.update_layout(
        title=dict(text=title, font=dict(color="#22D3EE", size=15), x=0.02),
        paper_bgcolor="#0A1128",
        font=dict(color="#FFFFFF", size=11),
        margin=dict(l=0, r=0, t=42, b=0),
        height=620,
        uirevision=f"camera-{camera_reset_id}",
        legend=dict(
            bgcolor="rgba(17, 28, 61, 0.85)",
            bordercolor="#1F6FEB",
            borderwidth=1,
            font=dict(color="#FFFFFF", size=12),
            itemsizing="constant",
        ),
        scene=dict(
            aspectmode="data",
            bgcolor="#050914",
            xaxis=dict(title="X - Left/Right (mm)", **axis_style),
            yaxis=dict(title="Y - Ant/Post (mm)", **axis_style),
            zaxis=dict(title="Z - Inf/Sup (mm)", **axis_style),
            camera=dict(
                eye=dict(x=1.55, y=-1.55, z=0.85),
                up=dict(x=0.0, y=0.0, z=1.0),
                center=dict(x=0.0, y=0.0, z=0.0),
            ),
        ),
    )
    return fig
