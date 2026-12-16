import { artTape } from "../Web/wwwroot/zxart.mjs";

const zxinfo = "https://api.zxinfo.dk/v5";
const zxart = "https://zxart.ee";
const allowedMachines = new Set(["ZX-Spectrum 16K", "ZX-Spectrum 16K/48K", "ZX-Spectrum 48K", "ZX-Spectrum 48K/128K"]);
const tapeName = /^[^/\\?#\x00-\x1f]+\.t(?:ap|zx)(?:\.zip)?$/i;
const maxTape = 16 * 1024 * 1024;
const cors = { "Access-Control-Allow-Origin": "*", "X-Content-Type-Options": "nosniff" };
const agent = "ZX-Spectrum-48K/1.0 (+https://zx-spectrum-48k.pectrum-48.workers.dev/)";

function error(status, message) {
    return new Response(message ?? null, { status, headers: cors });
}

async function metadata(url) {
    const response = await fetch(url, {
        headers: { "User-Agent": agent, Accept: "application/json" },
        signal: AbortSignal.timeout(9000), redirect: "manual",
        cf: { cacheEverything: true, cacheTtlByStatus: { "200-299": 3600, "400-599": -1 } }
    });
    if (!response.ok) {
        const source = url.startsWith(zxart) ? "ZX-Art" : "ZXInfo";
        throw new Error(source + " catalogue returned " + response.status);
    }
    return response.json();
}

function compatible(s) {
    return s?.contentType === "SOFTWARE" && s.xrated === 0 && allowedMachines.has(s.machineType)
        && /^(?:\w+ )?Game$/.test(s.genreType)
        && ["Available", "Not archived (available elsewhere)"].includes(s.availability);
}

function filesFor(id, s) {
    if (s.availability !== "Available") return [];
    const files = [];
    for (const release of s.releases ?? []) {
        for (const file of release.files ?? []) {
            const path = file.path ?? "";
            const name = path.split("/").pop();
            if (file.type !== "Tape image" || !tapeName.test(name) || /128|demo\b/i.test(name)
                || file.size > maxTape || /demo/i.test(file.origin ?? "")) continue;
            if (!/^\/pub\/sinclair\/games\/[a-z0-9]+\/[^/]+$/i.test(path)
                && path !== "/zxdb/sinclair/entries/" + String(id).padStart(7, "0") + "/" + name) continue;
            files.push(path);
        }
    }
    const priority = p => (/48k?\b/i.test(p.split("/").pop()) ? 0 : 2) + (/\.tap\b/i.test(p) ? 0 : 1);
    return [...new Set(files)].sort((a, b) => priority(a) - priority(b)).slice(0, 2);
}

async function search(params) {
    const term = (params.get("q") ?? "").replaceAll(".", "").replace(/[^\p{L}\p{N}]+/gu, " ").trim();
    const year = params.get("year");
    const page = Number(params.get("page") ?? 0);
    if (!Number.isInteger(page) || page < 0 || page > 50 ||
        (term.length < 2 && !year) || term.length > 100
        || (year && !/^(19[89]\d|20\d\d)$/.test(year))) return error(400);
    const size = term ? 32 : 100;
    const query = new URLSearchParams({ contenttype: "SOFTWARE", size, offset: page });
    if (year) query.set("year", year);
    if (!term) query.set("availability", "Available");
    const data = await metadata(zxinfo + "/search/" + (term ? encodeURIComponent(term) : "*") + "?" + query);
    const games = [];
    const unavailable = [];
    const key = s => s.toLowerCase().replace(/[^\p{L}\p{N}]/gu, "");
    for (const hit of data.hits.hits) {
        const s = hit._source;
        const id = Number(hit._id);
        if (!Number.isSafeInteger(id) || !s?.title || (year && String(s.originalYearOfRelease) !== year)) continue;
        if (!compatible(s)) {
            unavailable.push(id);
            continue;
        }
        const tapes = filesFor(id, s);
        // Look up external-only titles on exact searches, never crawl every result.
        if (!tapes.length && term && key(term) === key(s.title) && !games.length) {
            try {
                const art = await artTape(id, s.originalYearOfRelease, metadata);
                if (art) tapes.push("art/" + art.fileName);
            } catch {
                // Some hosts refuse server-side access. The browser can still check
                // the public catalogue and offer a normal, user-initiated download.
                tapes.push("manual");
            }
        }
        if (!tapes.length) continue;
        const cover = s.additionalDownloads?.find(f => f.type === "Inlay - Front")?.path;
        games.push({ id, title: s.title, year: String(s.originalYearOfRelease ?? ""),
            publisher: s.publishers?.[0]?.name ?? "", cover: /^\/(pub|zxdb)\//.test(cover) ? cover : "", tapes });
    }
    const more = page < 50 && (page + 1) * size < data.hits.total.value;
    return Response.json({ games, unavailable, more }, { headers: { ...cors, "Cache-Control": "public, max-age=300" } });
}

async function tape(id, slot) {
    // Resolve every path from fresh metadata. The browser can only supply an ID and a slot.
    const entry = await metadata(zxinfo + "/entries/" + id);
    if (Number(entry._id) !== id || !compatible(entry._source)) return error(403);
    let url;
    if (slot === "art") {
        const release = await artTape(id, entry._source.originalYearOfRelease, metadata);
        if (!release) return error(404);
        url = release.file;
    } else {
        const path = filesFor(id, entry._source)[Number(slot)];
        if (!path) return error(404);
        url = "https://spectrumcomputing.co.uk" + path.split("/").map(encodeURIComponent).join("/");
    }

    const response = await fetch(url, {
        headers: { "User-Agent": agent }, redirect: "manual", signal: AbortSignal.timeout(12000)
    });
    if (!response.ok || /text\/|html|json/i.test(response.headers.get("Content-Type")))
        return error(502, "Unexpected tape response " + response.status);
    const length = Number(response.headers.get("Content-Length"));
    if (length > maxTape) return error(413);
    const chunks = [];
    let size = 0;
    for await (const chunk of response.body) {
        size += chunk.byteLength;
        if (size > maxTape) return error(413);
        chunks.push(chunk);
    }
    if (!size) return error(502);
    return new Response(new Blob(chunks), { headers: { ...cors,
        "Content-Type": "application/octet-stream", "Cache-Control": "no-store",
        "X-Tape-Name": encodeURIComponent(decodeURIComponent(url.split("/").pop())),
        "Access-Control-Expose-Headers": "X-Tape-Name" } });
}

export default {
    async fetch(request) {
        const { pathname, searchParams } = new URL(request.url);
        if (request.method !== "GET") return error(405);
        try {
            if (pathname === "/api/search") return await search(searchParams);
            const match = pathname.match(/^\/api\/tape\/([1-9]\d{0,6})\/(0|1|art)$/);
            if (match) return await tape(Number(match[1]), match[2]);
            return error(404);
        } catch (e) {
            console.warn("Archive request failed", e.name, e.message);
            return error(502, /^(ZXInfo|ZX-Art) catalogue returned \d+$/.test(e.message)
                ? e.message : "Archive request failed: " + e.name);
        }
    }
};
