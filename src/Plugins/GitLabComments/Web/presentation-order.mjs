// Presentation only: never sort snapshot arrays in place or alter their digest.
export function newestNotes(notes = []) {
  return [...notes].sort((left, right) => Date.parse(right.createdAt) - Date.parse(left.createdAt) || right.id - left.id);
}
export function oldestNotes(notes = []) {
  return [...notes].sort((left, right) => Date.parse(left.createdAt) - Date.parse(right.createdAt) || left.id - right.id);
}
export function newestDiscussions(discussions = []) {
  const last = new Map(discussions.map(discussion => [discussion, newestNotes(discussion.notes)[0]]));
  return [...discussions].sort((left, right) => {
    const a = last.get(left), b = last.get(right);
    return (b ? Date.parse(b.createdAt) : 0) - (a ? Date.parse(a.createdAt) : 0) ||
      (b?.id ?? 0) - (a?.id ?? 0) || right.id.localeCompare(left.id);
  });
}
