// The path of the page being read, in segments, for the links to its other versions. On a page that does not exist
// it comes from the address bar, and an empty segment, a leading dot, or a `$` in it can turn such a link into one
// that leaves the site. Our pages need none of that, so such a path leads to the version's home page.
export const pageSegments = (relativePath) =>
    /^\w[\w.-]*(?:\/\w[\w.-]*)*$/.test(relativePath) ? relativePath.split('/') : ['index.md']
