use std::collections::HashMap;
use std::ptr::null_mut;
use windows_sys::core::w;
use windows_sys::Win32::Graphics::GdiPlus as gp;
use windows_sys::Win32::{
    Foundation::{POINT, RECT, SIZE},
    Graphics::Gdi::*,
};

// 生命周期覆盖 UI 消息循环，退出前释放 GDI+。初始化失败时继续使用 GDI。
pub struct Graphics(usize);
impl Graphics {
    pub fn start() -> Self {
        let mut token = 0;
        let input = gp::GdiplusStartupInput {
            GdiplusVersion: 1,
            SuppressExternalCodecs: 1,
            ..Default::default()
        };
        if unsafe { gp::GdiplusStartup(&mut token, &input, null_mut()) } != 0 {
            token = 0;
        }
        Self(token)
    }
}
impl Drop for Graphics {
    fn drop(&mut self) {
        if self.0 != 0 {
            unsafe { gp::GdiplusShutdown(self.0) }
        }
    }
}

type Color = u32;
pub const LEFT: u32 = DT_LEFT;
pub const CENTER: u32 = DT_CENTER;
pub const RIGHT: u32 = DT_RIGHT;

pub fn blend(a: Color, b: Color, opacity: f64) -> Color {
    let channel = |shift| {
        let first = ((a >> shift) & 255u32) as f64;
        let second = ((b >> shift) & 255u32) as f64;
        ((first + (second - first) * opacity).round() as u32) << shift
    };
    channel(16) | channel(8) | channel(0)
}

fn rgb(color: Color) -> Color {
    ((color >> 16) & 255) | (color & 0x00ff00) | ((color & 255) << 16)
}

pub struct Canvas {
    dc: HDC,
    pub dpi: u32,
    state: i32,
    fonts: HashMap<(i32, bool, bool), HFONT>,
    original_font: HGDIOBJ,
}

impl Canvas {
    pub fn new(dc: HDC, dpi: u32) -> Self {
        unsafe {
            let state = SaveDC(dc);
            SetBkMode(dc, TRANSPARENT as i32);
            SelectObject(dc, GetStockObject(DC_BRUSH));
            SelectObject(dc, GetStockObject(DC_PEN));
            Self {
                dc,
                dpi: dpi.max(1),
                state,
                fonts: HashMap::new(),
                original_font: GetCurrentObject(dc, OBJ_FONT as u32),
            }
        }
    }
    pub fn rect(&self, bounds: [i32; 4]) -> RECT {
        let [left, top, right, bottom] = bounds.map(|x| px(x, self.dpi));
        RECT {
            left,
            top,
            right,
            bottom,
        }
    }
    pub fn fill(&self, bounds: [i32; 4], color: Color) {
        unsafe {
            SetDCBrushColor(self.dc, rgb(color));
            FillRect(self.dc, &self.rect(bounds), GetStockObject(DC_BRUSH));
        }
    }
    pub fn gradient(&self, bounds: [i32; 4], top: Color, bottom: Color) {
        let r = self.rect(bounds);
        if r.right <= r.left || r.bottom <= r.top {
            return;
        }
        let vertex = |x, y, c: Color| TRIVERTEX {
            x,
            y,
            Red: ((c >> 16) & 255) as u16 * 257,
            Green: ((c >> 8) & 255) as u16 * 257,
            Blue: (c & 255) as u16 * 257,
            Alpha: 65535,
        };
        let v = [
            vertex(r.left, r.top, top),
            vertex(r.right, r.bottom, bottom),
        ];
        let mesh = GRADIENT_RECT {
            UpperLeft: 0,
            LowerRight: 1,
        };
        if unsafe {
            GradientFill(
                self.dc,
                v.as_ptr(),
                2,
                (&mesh as *const GRADIENT_RECT).cast(),
                1,
                GRADIENT_FILL_RECT_V,
            )
        } == 0
        {
            self.fill(bounds, top);
        }
    }
    // 不跨 GDI 文字绘制持有 Graphics，以免混用 HDC 的两种绘制状态。
    fn vector(&self, draw: impl FnOnce(*mut gp::GpGraphics) -> bool) -> bool {
        unsafe {
            let mut g = null_mut();
            if gp::GdipCreateFromHDC(self.dc, &mut g) != 0 {
                return false;
            }
            gp::GdipSetSmoothingMode(g, gp::SmoothingModeAntiAlias);
            gp::GdipSetPixelOffsetMode(g, gp::PixelOffsetModeHalf);
            let ok = draw(g);
            gp::GdipDeleteGraphics(g);
            ok
        }
    }
    fn outline(
        &self,
        r: RECT,
        radius: i32,
        fill: Color,
        border: Color,
        end: Option<Color>,
    ) -> bool {
        let inset = if border == fill { 0. } else { 0.5 };
        let (l, t, w, h) = (
            r.left as f32 + inset,
            r.top as f32 + inset,
            (r.right - r.left) as f32 - inset * 2.,
            (r.bottom - r.top) as f32 - inset * 2.,
        );
        let d = (radius as f32 * 2. * self.dpi as f32 / 96.).min(w).min(h);
        if d <= 0. {
            return false;
        }
        self.vector(|g| unsafe {
            let mut path = null_mut();
            if gp::GdipCreatePath(gp::FillModeAlternate, &mut path) != 0 {
                return false;
            }
            for (x, y, angle) in [
                (l, t, 180.),
                (l + w - d, t, 270.),
                (l + w - d, t + h - d, 0.),
                (l, t + h - d, 90.),
            ] {
                gp::GdipAddPathArc(path, x, y, d, d, angle, 90.);
            }
            gp::GdipClosePathFigure(path);
            let mut brush: *mut gp::GpBrush = null_mut();
            if let Some(end) = end {
                let mut fade = null_mut();
                if gp::GdipCreateLineBrush(
                    &gp::PointF { X: l, Y: t },
                    &gp::PointF { X: l + w, Y: t + h },
                    fill | 0xff000000,
                    end | 0xff000000,
                    gp::WrapModeTileFlipXY,
                    &mut fade,
                ) == 0
                {
                    brush = fade.cast();
                }
            } else {
                let mut solid = null_mut();
                if gp::GdipCreateSolidFill(fill | 0xff000000, &mut solid) == 0 {
                    brush = solid.cast();
                }
            }
            let mut ok = !brush.is_null();
            if ok {
                ok = gp::GdipFillPath(g, brush, path) == 0;
                gp::GdipDeleteBrush(brush);
            }
            if border != fill {
                let mut pen = null_mut();
                if gp::GdipCreatePen1(border | 0xff000000, 1., gp::UnitPixel, &mut pen) == 0 {
                    ok &= gp::GdipDrawPath(g, pen, path) == 0;
                    gp::GdipDeletePen(pen);
                } else {
                    ok = false;
                }
            }
            gp::GdipDeletePath(path);
            ok
        })
    }
    pub fn wash(&self, bounds: [i32; 4], radius: i32, start: Color, end: Color) {
        if !self.outline(self.rect(bounds), radius, start, start, Some(end)) {
            self.round(bounds, radius, start, start);
        }
    }
    pub fn round(&self, bounds: [i32; 4], radius: i32, fill: Color, border: Color) {
        if bounds[2] <= bounds[0] || bounds[3] <= bounds[1] {
            return;
        }
        let r = self.rect(bounds);
        if self.outline(r, radius, fill, border, None) {
            return;
        }
        let diameter = px(radius * 2, self.dpi);
        unsafe {
            SetDCBrushColor(self.dc, rgb(fill));
            SetDCPenColor(self.dc, rgb(border));
            RoundRect(
                self.dc, r.left, r.top, r.right, r.bottom, diameter, diameter,
            );
        }
    }
    pub fn dot(&self, x: i32, y: i32, diameter: i32, color: Color) {
        let r = self.rect([x, y, x + diameter, y + diameter]);
        if self.outline(r, diameter, color, color, None) {
            return;
        }
        unsafe {
            SetDCBrushColor(self.dc, rgb(color));
            SetDCPenColor(self.dc, rgb(color));
            Ellipse(self.dc, r.left, r.top, r.right, r.bottom);
        }
    }
    pub fn line(&self, points: &[(i32, i32)], color: Color, thickness: i32) {
        if points.len() < 2 {
            return;
        }
        let scale = self.dpi as f32 / 96.;
        if self.vector(|g| unsafe {
            let mut pen = null_mut();
            if gp::GdipCreatePen1(
                color | 0xff000000,
                thickness as f32 * scale,
                gp::UnitPixel,
                &mut pen,
            ) != 0
            {
                return false;
            }
            gp::GdipSetPenLineJoin(pen, gp::LineJoinRound);
            gp::GdipSetPenStartCap(pen, gp::LineCapRound);
            gp::GdipSetPenEndCap(pen, gp::LineCapRound);
            let curve: Vec<_> = points
                .iter()
                .map(|&(x, y)| gp::PointF {
                    X: x as f32 * scale + 0.5,
                    Y: y as f32 * scale + 0.5,
                })
                .collect();
            let ok = gp::GdipDrawLines(g, pen, curve.as_ptr(), curve.len() as i32) == 0;
            gp::GdipDeletePen(pen);
            ok
        }) {
            return;
        }
        let points: Vec<_> = points
            .iter()
            .map(|&(x, y)| POINT {
                x: px(x, self.dpi),
                y: px(y, self.dpi),
            })
            .collect();

        unsafe {
            if thickness <= 1 {
                SetDCPenColor(self.dc, rgb(color));
                Polyline(self.dc, points.as_ptr(), points.len() as i32);
                return;
            }
            let pen = CreatePen(PS_SOLID, px(thickness, self.dpi), rgb(color));
            if !pen.is_null() {
                let previous = SelectObject(self.dc, pen);
                Polyline(self.dc, points.as_ptr(), points.len() as i32);
                SelectObject(self.dc, previous);
                DeleteObject(pen);
            }
        }
    }
    pub fn area(&self, points: &[(i32, i32)], base: i32, color: Color) {
        if points.len() < 2 {
            return;
        }
        let mut points: Vec<_> = points
            .iter()
            .map(|&(x, y)| POINT {
                x: px(x, self.dpi),
                y: px(y, self.dpi),
            })
            .collect();
        let y = px(base, self.dpi);
        points.push(POINT {
            x: points.last().unwrap().x,
            y,
        });
        points.push(POINT { x: points[0].x, y });
        let top = points.iter().map(|p| p.y).min().unwrap_or(y);
        if y > top
            && self.vector(|g| unsafe {
                let mut brush = null_mut();
                if gp::GdipCreateLineBrush(
                    &gp::PointF {
                        X: 0.,
                        Y: top as f32,
                    },
                    &gp::PointF { X: 0., Y: y as f32 },
                    color | 0x66000000,
                    color | 0x04000000,
                    gp::WrapModeTileFlipXY,
                    &mut brush,
                ) != 0
                {
                    return false;
                }
                let polygon: Vec<_> = points
                    .iter()
                    .map(|p| gp::Point { X: p.x, Y: p.y })
                    .collect();
                let ok = gp::GdipFillPolygonI(
                    g,
                    brush.cast(),
                    polygon.as_ptr(),
                    polygon.len() as i32,
                    gp::FillModeAlternate,
                ) == 0;
                gp::GdipDeleteBrush(brush.cast());
                ok
            })
        {
            return;
        }
        let color = blend(0x103338, color, 0.18);
        unsafe {
            SetDCPenColor(self.dc, rgb(color));
            SetDCBrushColor(self.dc, rgb(color));
            Polygon(self.dc, points.as_ptr(), points.len() as i32);
        }
    }
    fn font(&mut self, text: &str, size: i32, bold: bool) {
        let cjk = text.chars().any(|c| matches!(c, '\u{2e80}'..='\u{a4cf}' | '\u{ac00}'..='\u{d7af}' | '\u{f900}'..='\u{faff}' | '\u{ff00}'..='\u{ffef}' | '\u{20000}'..='\u{2fa1f}'));
        let face = if cjk {
            w!("Microsoft YaHei UI")
        } else {
            w!("Segoe UI")
        };
        let font = *self
            .fonts
            .entry((size, bold, cjk))
            .or_insert_with(|| unsafe {
                CreateFontW(
                    -px(size, self.dpi),
                    0,
                    0,
                    0,
                    if bold {
                        FW_SEMIBOLD as i32
                    } else {
                        FW_NORMAL as i32
                    },
                    0,
                    0,
                    0,
                    DEFAULT_CHARSET as u32,
                    OUT_DEFAULT_PRECIS as u32,
                    CLIP_DEFAULT_PRECIS as u32,
                    CLEARTYPE_QUALITY as u32,
                    DEFAULT_PITCH as u32,
                    face,
                )
            });
        if !font.is_null() {
            unsafe { SelectObject(self.dc, font) };
        }
    }
    pub fn text(
        &mut self,
        bounds: [i32; 4],
        text: &str,
        size: i32,
        color: Color,
        bold: bool,
        align: u32,
    ) {
        if text.is_empty() || bounds[2] <= bounds[0] || bounds[3] <= bounds[1] {
            return;
        }
        self.font(text, size, bold);
        let mut wide = [0u16; 512];
        let length = encode(text, &mut wide);
        unsafe {
            SetTextColor(self.dc, rgb(color));
            // 表格中大量短数值无需完整的段落布局。需要省略或字体回退时仍走 DrawTextW。
            if text.is_ascii() && !text.as_bytes().iter().any(u8::is_ascii_control) {
                let r = self.rect(bounds);
                let mut extent = SIZE::default();
                if GetTextExtentPoint32W(self.dc, wide.as_ptr(), length, &mut extent) != 0
                    && extent.cx < r.right - r.left
                    && extent.cy <= r.bottom - r.top
                {
                    let x = match align {
                        RIGHT => r.right - extent.cx,
                        CENTER => r.left + (r.right - r.left - extent.cx) / 2,
                        _ => r.left,
                    };
                    let y = r.top + (r.bottom - r.top - extent.cy) / 2;
                    if TextOutW(self.dc, x, y, wide.as_ptr(), length) != 0 {
                        return;
                    }
                }
            }
            DrawTextW(
                self.dc,
                wide.as_ptr(),
                length,
                &mut self.rect(bounds),
                align | DT_SINGLELINE | DT_VCENTER | DT_END_ELLIPSIS | DT_NOPREFIX,
            );
        }
    }
    pub fn text_width(&mut self, text: &str, size: i32, bold: bool) -> i32 {
        self.font(text, size, bold);
        let mut wide = [0u16; 512];
        let length = encode(text, &mut wide);
        let mut span = SIZE::default();
        unsafe { GetTextExtentPoint32W(self.dc, wide.as_ptr(), length, &mut span) };
        dip(span.cx, self.dpi).saturating_add(1)
    }
}

fn encode(text: &str, wide: &mut [u16; 512]) -> i32 {
    let mut length = 0;
    for ch in text.chars() {
        let next = length + ch.len_utf16();
        if next > wide.len() {
            break;
        }
        ch.encode_utf16(&mut wide[length..next]);
        length = next;
    }
    length as i32
}

impl Drop for Canvas {
    fn drop(&mut self) {
        unsafe {
            if self.state != 0 {
                RestoreDC(self.dc, self.state);
            } else {
                SelectObject(self.dc, self.original_font);
            }
            for &font in self.fonts.values() {
                if !font.is_null() {
                    DeleteObject(font);
                }
            }
        }
    }
}

pub fn px(value: i32, dpi: u32) -> i32 {
    ((i64::from(value) * i64::from(dpi.max(1)) + 48) / 96) as i32
}
pub fn dip(value: i32, dpi: u32) -> i32 {
    ((i64::from(value) * 96 + i64::from(dpi.max(1)) / 2) / i64::from(dpi.max(1))) as i32
}
