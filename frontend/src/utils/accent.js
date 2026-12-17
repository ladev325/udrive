// Each accent has a muted tint (page background, panels, text) and a brighter color for buttons,
// icons and highlights. The tint doubles as the id saved in localStorage.
export const ACCENTS = [
  { tint: '#6bb8c7', color: '#3fcbe0' },
  { tint: '#9b8fd6', color: '#a48bff' },
  { tint: '#74b893', color: '#4fd18b' },
  { tint: '#d2a35f', color: '#f2b24a' },
  { tint: '#cf7f86', color: '#f4707d' },
  { tint: '#7c9fd8', color: '#5c9dff' },
];
export const DEFAULT_ACCENT = ACCENTS[0].tint;

export const normalizeAccent = (tint) => (ACCENTS.some((accent) => accent.tint === tint) ? tint : DEFAULT_ACCENT);

export const accentColorOf = (tint) => (ACCENTS.find((accent) => accent.tint === tint) || ACCENTS[0]).color;
