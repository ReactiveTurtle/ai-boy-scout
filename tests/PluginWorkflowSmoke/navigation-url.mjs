/** Strict route identity, ignoring only equivalent query/fragment URL encoding and query-key order. */
export function sameNavigationUrl(actual, expected) {
  try {
    const address = value => {
      const url = new URL(value);
      return { origin: url.origin, pathname: url.pathname, fragment: decodeURIComponent(url.hash.slice(1)),
        query: [...new Set(url.searchParams.keys())].sort().map(key => [key, url.searchParams.getAll(key)]) };
    };
    return JSON.stringify(address(actual)) === JSON.stringify(address(expected));
  } catch { return false; }
}
