export const address = (comparison, file) => `${comparison}:${file.id}`;
export function navigationTree(files, prefix = '') {
  const folders = new Map(), leaves = [];
  for (const file of files) {
    const relative = file.path.slice(prefix.length), slash = relative.indexOf('/');
    if (slash < 0) leaves.push({ file, name: relative });
    else { const name = relative.slice(0, slash); if (!folders.has(name)) folders.set(name, []); folders.get(name).push(file); }
  }
  return [...[...folders].sort(([a], [b]) => a.localeCompare(b, 'ru')).map(([name, children]) => {
    let node = { name, path: prefix + name + '/', paths: [prefix + name + '/'], count: children.length, children: navigationTree(children, prefix + name + '/') };
    while (node.children.length === 1 && !node.children[0].file) {
      const child = node.children[0];
      node = { ...node, name: node.name + '/' + child.name, path: child.path, paths: [...node.paths, ...child.paths], children: child.children };
    }
    return node;
  }),
    ...leaves];
}
export const folderCollapsed = (node, comparison, collapsed) => node.paths.some(path => collapsed.has(comparison + ':' + path));
export function toggleTreeFolder(node, comparison, collapsed) {
  const next = new Set(collapsed);
  if (folderCollapsed(node, comparison, collapsed)) for (const path of node.paths) next.delete(comparison + ':' + path);
  else next.add(comparison + ':' + node.path);
  return next;
}
