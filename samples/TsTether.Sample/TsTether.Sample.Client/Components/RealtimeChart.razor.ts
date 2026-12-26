import type { RealtimeChartJs, RealtimeChartEvents, ChartPoint } from "./RealtimeChart.razor.contract.d.ts";

interface TsTetherDiagnostics {
  activeInstances: number;
  activeListeners: number;
  totalCreated: number;
  totalDisposed: number;
}

declare global {
  interface Window {
    __tsTetherDiag?: TsTetherDiagnostics;
  }
}

function getDiagnostics(): TsTetherDiagnostics {
  const existing = window.__tsTetherDiag;
  if (existing) {
    return existing;
  }
  const created: TsTetherDiagnostics = {
    activeInstances: 0,
    activeListeners: 0,
    totalCreated: 0,
    totalDisposed: 0,
  };
  window.__tsTetherDiag = created;
  return created;
}

function withAlpha(hex: string, alpha: number): string {
  const clean = hex.replace("#", "");
  if (clean.length === 6) {
    const r = parseInt(clean.slice(0, 2), 16);
    const g = parseInt(clean.slice(2, 4), 16);
    const b = parseInt(clean.slice(4, 6), 16);
    if (!Number.isNaN(r) && !Number.isNaN(g) && !Number.isNaN(b)) {
      return `rgba(${r}, ${g}, ${b}, ${alpha})`;
    }
  }
  return `rgba(56, 189, 248, ${alpha})`;
}

export function create(host: HTMLElement, dotnet: RealtimeChartEvents): RealtimeChartJs {
  const diag = getDiagnostics();
  diag.activeInstances += 1;
  diag.totalCreated += 1;

  const canvas = document.createElement("canvas");
  canvas.className = "tt-chart-canvas";
  canvas.setAttribute("role", "img");
  canvas.setAttribute("aria-label", "Realtime chart");
  canvas.tabIndex = 0;
  canvas.style.display = "block";
  canvas.style.width = "100%";
  canvas.style.height = "100%";
  canvas.style.cursor = "crosshair";
  host.replaceChildren(canvas);

  const ctx = canvas.getContext("2d");

  let points: ChartPoint[] = [];
  let title = "Realtime series";
  let strokeColor = "#38bdf8";
  let selectedIndex = -1;
  let hoveredIndex = -1;
  let rafId = 0;
  let disposed = false;

  const padding = { top: 20, right: 18, bottom: 30, left: 48 };

  const getChartBounds = () => {
    const rect = canvas.getBoundingClientRect();
    const width = Math.max(240, rect.width || host.clientWidth || 480);
    const height = Math.max(160, rect.height || host.clientHeight || 220);
    const plotW = Math.max(1, width - padding.left - padding.right);
    const plotH = Math.max(1, height - padding.top - padding.bottom);
    return { width, height, plotW, plotH };
  };

  const getScale = () => {
    if (points.length === 0) {
      return { minVal: 0, maxVal: 100 };
    }
    let minVal = points[0].value;
    let maxVal = points[0].value;
    for (let i = 1; i < points.length; i += 1) {
      const v = points[i].value;
      if (v < minVal) minVal = v;
      if (v > maxVal) maxVal = v;
    }
    if (Math.abs(maxVal - minVal) < 1e-6) {
      minVal -= 5;
      maxVal += 5;
    } else {
      const margin = (maxVal - minVal) * 0.12;
      minVal -= margin;
      maxVal += margin;
    }
    return { minVal, maxVal };
  };

  const pointCoords = (index: number, plotW: number, plotH: number, minVal: number, maxVal: number) => {
    const denom = Math.max(1, points.length - 1);
    const x = padding.left + (points.length === 1 ? plotW / 2 : (index / denom) * plotW);
    const norm = (points[index].value - minVal) / (maxVal - minVal);
    const y = padding.top + (1 - norm) * plotH;
    return { x, y };
  };

  const findNearestIndex = (clientX: number): number => {
    if (points.length === 0) return -1;
    const rect = canvas.getBoundingClientRect();
    const plotW = Math.max(1, rect.width - padding.left - padding.right);
    const relX = Math.min(Math.max(clientX - rect.left - padding.left, 0), plotW);
    if (points.length === 1) return 0;
    const ratio = relX / plotW;
    return Math.min(points.length - 1, Math.max(0, Math.round(ratio * (points.length - 1))));
  };

  const updateAriaLabel = () => {
    const sel = selectedIndex >= 0 && selectedIndex < points.length
      ? `; selected ${points[selectedIndex].label} value ${points[selectedIndex].value.toFixed(1)}`
      : "";
    canvas.setAttribute("aria-label", `${title}: ${points.length} points${sel}`);
  };

  const draw = () => {
    rafId = 0;
    if (disposed || !ctx) {
      return;
    }

    const { width, height, plotW, plotH } = getChartBounds();
    const dpr = Math.max(1, window.devicePixelRatio || 1);
    const pixelW = Math.round(width * dpr);
    const pixelH = Math.round(height * dpr);
    if (canvas.width !== pixelW || canvas.height !== pixelH) {
      canvas.width = pixelW;
      canvas.height = pixelH;
    }

    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, width, height);

    // Subtle background panel
    ctx.fillStyle = "#0f172a";
    ctx.fillRect(0, 0, width, height);

    const { minVal, maxVal } = getScale();
    const gridLines = 4;

    ctx.font = "11px ui-sans-serif, system-ui, -apple-system, sans-serif";
    ctx.textBaseline = "middle";
    ctx.textAlign = "right";

    for (let i = 0; i <= gridLines; i += 1) {
      const ratio = i / gridLines;
      const y = padding.top + ratio * plotH;
      const value = maxVal - ratio * (maxVal - minVal);

      ctx.strokeStyle = i === gridLines ? "rgba(148, 163, 184, 0.35)" : "rgba(148, 163, 184, 0.14)";
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.moveTo(padding.left, Math.round(y) + 0.5);
      ctx.lineTo(padding.left + plotW, Math.round(y) + 0.5);
      ctx.stroke();

      ctx.fillStyle = "#94a3b8";
      ctx.fillText(value.toFixed(0), padding.left - 8, y);
    }

    // Y-axis baseline
    ctx.strokeStyle = "rgba(148, 163, 184, 0.35)";
    ctx.beginPath();
    ctx.moveTo(padding.left + 0.5, padding.top);
    ctx.lineTo(padding.left + 0.5, padding.top + plotH);
    ctx.stroke();

    if (points.length === 0) {
      ctx.fillStyle = "#94a3b8";
      ctx.textAlign = "center";
      ctx.fillText("Waiting for data...", padding.left + plotW / 2, padding.top + plotH / 2);
      return;
    }

    // Area fill
    const gradient = ctx.createLinearGradient(0, padding.top, 0, padding.top + plotH);
    gradient.addColorStop(0, withAlpha(strokeColor, 0.34));
    gradient.addColorStop(1, withAlpha(strokeColor, 0.02));

    ctx.beginPath();
    const first = pointCoords(0, plotW, plotH, minVal, maxVal);
    ctx.moveTo(first.x, padding.top + plotH);
    ctx.lineTo(first.x, first.y);
    for (let i = 1; i < points.length; i += 1) {
      const p = pointCoords(i, plotW, plotH, minVal, maxVal);
      ctx.lineTo(p.x, p.y);
    }
    const last = pointCoords(points.length - 1, plotW, plotH, minVal, maxVal);
    ctx.lineTo(last.x, padding.top + plotH);
    ctx.closePath();
    ctx.fillStyle = gradient;
    ctx.fill();

    // Line stroke
    ctx.beginPath();
    ctx.moveTo(first.x, first.y);
    for (let i = 1; i < points.length; i += 1) {
      const p = pointCoords(i, plotW, plotH, minVal, maxVal);
      ctx.lineTo(p.x, p.y);
    }
    ctx.strokeStyle = strokeColor;
    ctx.lineWidth = 2.25;
    ctx.lineJoin = "round";
    ctx.lineCap = "round";
    ctx.stroke();

    // X-axis ticks (start, middle, end)
    ctx.fillStyle = "#94a3b8";
    ctx.textBaseline = "top";
    const tickIndices = points.length === 1
      ? [0]
      : points.length === 2
        ? [0, 1]
        : [0, Math.floor((points.length - 1) / 2), points.length - 1];
    for (let t = 0; t < tickIndices.length; t += 1) {
      const idx = tickIndices[t];
      const p = pointCoords(idx, plotW, plotH, minVal, maxVal);
      ctx.textAlign = idx === 0 ? "left" : idx === points.length - 1 ? "right" : "center";
      ctx.fillText(points[idx].label, p.x, padding.top + plotH + 8);
    }

    // Hover guide
    if (hoveredIndex >= 0 && hoveredIndex < points.length) {
      const hp = pointCoords(hoveredIndex, plotW, plotH, minVal, maxVal);
      ctx.strokeStyle = "rgba(226, 232, 240, 0.25)";
      ctx.setLineDash([4, 4]);
      ctx.beginPath();
      ctx.moveTo(hp.x, padding.top);
      ctx.lineTo(hp.x, padding.top + plotH);
      ctx.stroke();
      ctx.setLineDash([]);
    }

    // Point markers (draw sparingly if dense)
    const drawAllDots = points.length <= 36;
    for (let i = 0; i < points.length; i += 1) {
      if (!drawAllDots && i !== selectedIndex && i !== hoveredIndex && i !== points.length - 1) {
        continue;
      }
      const p = pointCoords(i, plotW, plotH, minVal, maxVal);
      const isSelected = i === selectedIndex;
      const isHovered = i === hoveredIndex;

      if (isSelected) {
        ctx.beginPath();
        ctx.arc(p.x, p.y, 9, 0, Math.PI * 2);
        ctx.fillStyle = withAlpha(strokeColor, 0.28);
        ctx.fill();
      }

      ctx.beginPath();
      ctx.arc(p.x, p.y, isSelected ? 5 : isHovered ? 4 : 2.5, 0, Math.PI * 2);
      ctx.fillStyle = isSelected ? "#f8fafc" : strokeColor;
      ctx.fill();
      if (isSelected) {
        ctx.lineWidth = 2;
        ctx.strokeStyle = strokeColor;
        ctx.stroke();
      }
    }

    // Selected point readout pill
    if (selectedIndex >= 0 && selectedIndex < points.length) {
      const sp = pointCoords(selectedIndex, plotW, plotH, minVal, maxVal);
      const text = `${points[selectedIndex].label}: ${points[selectedIndex].value.toFixed(1)}`;
      ctx.font = "600 11px ui-sans-serif, system-ui, -apple-system, sans-serif";
      const tw = ctx.measureText(text).width + 12;
      const bx = Math.min(Math.max(sp.x - tw / 2, padding.left), padding.left + plotW - tw);
      const by = Math.max(4, sp.y - 26);

      ctx.fillStyle = "#1e293b";
      ctx.strokeStyle = strokeColor;
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.roundRect(bx, by, tw, 18, 4);
      ctx.fill();
      ctx.stroke();

      ctx.fillStyle = "#f8fafc";
      ctx.textAlign = "left";
      ctx.textBaseline = "middle";
      ctx.fillText(text, bx + 6, by + 9);
    }
  };

  const scheduleDraw = () => {
    if (disposed || rafId !== 0) {
      return;
    }
    rafId = window.requestAnimationFrame(draw);
  };

  const notifySelection = (index: number) => {
    if (disposed || index < 0 || index >= points.length) {
      return;
    }
    selectedIndex = index;
    updateAriaLabel();
    scheduleDraw();
    void dotnet.invokeMethodAsync("onPointSelected", index, points[index].value).catch(() => {
      // Blazor Server circuit may be disconnected or disposed before the callback settles.
    });
  };

  const onClick = (ev: MouseEvent) => {
    const idx = findNearestIndex(ev.clientX);
    if (idx >= 0) {
      notifySelection(idx);
    }
  };

  const onPointerMove = (ev: PointerEvent) => {
    const idx = findNearestIndex(ev.clientX);
    if (idx !== hoveredIndex) {
      hoveredIndex = idx;
      scheduleDraw();
    }
  };

  const onPointerLeave = () => {
    if (hoveredIndex !== -1) {
      hoveredIndex = -1;
      scheduleDraw();
    }
  };

  const onKeyDown = (ev: KeyboardEvent) => {
    if (points.length === 0) return;
    if (ev.key === "ArrowRight") {
      ev.preventDefault();
      notifySelection(Math.min(points.length - 1, selectedIndex < 0 ? 0 : selectedIndex + 1));
    } else if (ev.key === "ArrowLeft") {
      ev.preventDefault();
      notifySelection(Math.max(0, selectedIndex < 0 ? points.length - 1 : selectedIndex - 1));
    } else if (ev.key === "Enter" || ev.key === " ") {
      ev.preventDefault();
      notifySelection(selectedIndex < 0 ? points.length - 1 : selectedIndex);
    }
  };

  canvas.addEventListener("click", onClick);
  canvas.addEventListener("pointermove", onPointerMove);
  canvas.addEventListener("pointerleave", onPointerLeave);
  canvas.addEventListener("keydown", onKeyDown);
  diag.activeListeners += 4;

  let resizeObserver: ResizeObserver | null = null;
  if (typeof ResizeObserver !== "undefined") {
    resizeObserver = new ResizeObserver(() => {
      scheduleDraw();
    });
    resizeObserver.observe(host);
    diag.activeListeners += 1;
  }

  scheduleDraw();

  return {
    setData(nextPoints: ChartPoint[], nextTitle: string, nextStrokeColor: string) {
      if (disposed) return;
      points = nextPoints.slice();
      title = nextTitle;
      strokeColor = nextStrokeColor;
      if (selectedIndex >= points.length) {
        selectedIndex = points.length - 1;
      }
      updateAriaLabel();
      scheduleDraw();
    },
    appendPoint(point: ChartPoint, maxPoints: number) {
      if (disposed) return;
      points.push(point);
      const limit = Math.max(2, maxPoints);
      while (points.length > limit) {
        points.shift();
        if (selectedIndex >= 0) {
          selectedIndex -= 1;
        }
      }
      updateAriaLabel();
      scheduleDraw();
    },
    selectPoint(index: number) {
      if (disposed) return;
      if (index < 0 || index >= points.length) {
        selectedIndex = -1;
        updateAriaLabel();
        scheduleDraw();
        return;
      }
      selectedIndex = index;
      updateAriaLabel();
      scheduleDraw();
    },
    dispose() {
      if (disposed) return;
      disposed = true;

      if (rafId !== 0) {
        window.cancelAnimationFrame(rafId);
        rafId = 0;
      }

      canvas.removeEventListener("click", onClick);
      canvas.removeEventListener("pointermove", onPointerMove);
      canvas.removeEventListener("pointerleave", onPointerLeave);
      canvas.removeEventListener("keydown", onKeyDown);
      diag.activeListeners -= 4;

      if (resizeObserver) {
        resizeObserver.disconnect();
        resizeObserver = null;
        diag.activeListeners -= 1;
      }

      host.replaceChildren();
      diag.activeInstances -= 1;
      diag.totalDisposed += 1;
    },
  };
}
