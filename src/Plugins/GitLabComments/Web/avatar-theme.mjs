// Fixed accessible pairs, not unconstrained random RGB. The hash is presentation,
// never ownership/authentication; use immutable GitLab ID rather than username.
const palette = [
  ['#e6f3eb', '#205c3b'], ['#e8f0fc', '#254e85'],
  ['#f0eafa', '#644095'], ['#fff0df', '#804a16'],
  ['#fceaf0', '#8e3558'], ['#def2f1', '#215f60'],
  ['#e9edf2', '#45536a'], ['#fff5d4', '#715818'],
];
export function avatarTheme(authorId, mergeRequestUrl) {
  const key = new URL(mergeRequestUrl).origin + ':' + authorId;
  let hash = 2166136261;
  for (const character of key) hash = Math.imul(hash ^ character.charCodeAt(0), 16777619) >>> 0;
  const [background, foreground] = palette[hash % palette.length];
  return { background, foreground };
}
export function avatarStyle(authorId, mergeRequestUrl) {
  const theme = avatarTheme(authorId, mergeRequestUrl);
  return `--avatar-bg:${theme.background};--avatar-ink:${theme.foreground}`;
}
