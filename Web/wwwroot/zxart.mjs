const zxart = "https://zxart.ee";
const tapeName = /^[^/\\?#\x00-\x1f]+\.t(?:ap|zx)(?:\.zip)?$/i;

// Different editions can share a title. Match the imported ZXDB ID, never just the name.
export async function artTape(id, year, metadata) {
    if (!Number.isInteger(year)) return;
    const info = await metadata(zxart + "/api/export:zxProd/filter:zxProdYear=" + year + ";zxProdStatus=allowed/limit:500");
    const prod = info.responseData?.zxProd?.find(p => Number(p.importIds?.zxdb) === id && p.legalStatus === "allowed");
    if (!prod) return;
    const ids = prod.releasesIds?.filter(Number.isSafeInteger).slice(0, 32);
    if (!ids?.length) return;
    const data = await metadata(zxart + "/api/export:zxRelease/filter:zxReleaseId=" + ids.join(",") + "/limit:32");
    const candidates = (data.responseData?.zxRelease ?? []).filter(r =>
        ids.includes(r.id) && r.prodId === prod.id && r.releaseType === "original" &&
        tapeName.test(r.fileName) && !/128/i.test(r.fileName) &&
        !r.hardwareRequired?.some(h => /128|pentagon|scorp|next|trdos/i.test(h)) &&
        r.file === zxart + "/releasefile/id:" + r.id + "/" + r.fileName);
    return candidates.find(r => r.language?.includes("en")) ?? candidates[0];
}

export async function downloadLink(id, year) {
    const release = await artTape(id, Number(year), async url => {
        const response = await fetch(url, { credentials: "omit", signal: AbortSignal.timeout(10000) });
        if (!response.ok) throw new Error("ZX-Art catalogue unavailable");
        return response.json();
    });
    return release?.file ?? null;
}
