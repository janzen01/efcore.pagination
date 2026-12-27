// The path of the page being read, in segments, for the links to its other versions. On a page that does not exist
// it comes from the address bar, and an empty segment or a `$` in it can turn such a link into one that leaves the
// site. Our pages need none of that, so any other path leads to the version's home page.
export const pageSegments = (relativePath) =>
    /^[\w.-]+(?:\/[\w.-]+)*$/.test(relativePath) ? relativePath.split('/') : ['index.md']
