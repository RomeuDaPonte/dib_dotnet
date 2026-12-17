// The build id the server wrote into this page (<meta name="dib4t-build">, AppBuildTexts.MetaName), or null.
export function loadedBuild() {
  return document.querySelector('meta[name="dib4t-build"]')?.getAttribute("content") || null;
}
