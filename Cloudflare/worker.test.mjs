import { test } from "node:test";
import assert from "node:assert/strict";
import worker from "./worker.mjs";

const request = path => worker.fetch(new Request("https://example.org/api/" + path));
const entry = {
    _id: "0004965",
    _source: {
        title: "S.T.U.N. Runner", genreType: "Arcade Game", contentType: "SOFTWARE",
        machineType: "ZX-Spectrum 48K/128K", xrated: 0, availability: "Available",
        originalYearOfRelease: 1990, releases: [{files: [
            "Runner128.tap.zip", "Runner.tzx.zip", "Runner48.tap.zip", "Runner.dsk.zip", "../other.tap.zip"
        ].map(name => ({ type: "Tape image", path: "/pub/sinclair/games/s/" + name })) }]
    }
};

test("only a validated 48K tape from this entry can be fetched", async t => {
    t.mock.method(globalThis, "fetch", async url => {
        if (url === "https://api.zxinfo.dk/v5/entries/4965") return Response.json(entry);
        assert.equal(url, "https://spectrumcomputing.co.uk/pub/sinclair/games/s/Runner48.tap.zip");
        return new Response(new Uint8Array([80, 75]));
    });
    assert.equal((await request("tape/4965/0")).headers.get("X-Tape-Name"), "Runner48.tap.zip");
    assert.equal((await request("tape/4965/2")).status, 404);
    assert.equal((await request("tape/https://example.org")).status, 404);
    assert.equal(fetch.mock.callCount(), 2);
});

test("a withdrawn title cannot be loaded using an old catalogue or alternate source", async t => {
    const denied = structuredClone(entry);
    denied._source.availability = "Distribution denied";
    t.mock.method(globalThis, "fetch", async () => Response.json(denied));
    for (const slot of ["0", "art"])
        assert.equal((await request("tape/4965/" + slot)).status, 403);
    assert.equal(fetch.mock.callCount(), 2);
});

test("search removes 128K-only titles and paginates by year", async t => {
    const other = structuredClone(entry);
    other._id = "0001234";
    other._source.machineType = "ZX-Spectrum 128K";
    t.mock.method(globalThis, "fetch", async url => {
        assert.equal(new URL(url).searchParams.get("offset"), "1");
        return Response.json({ hits: { hits: [other, entry], total: { value: 201 } } });
    });
    const response = await request("search?year=1990&page=1");
    assert.equal(response.headers.get("Access-Control-Allow-Origin"), "*");
    const { games, unavailable, more } = await response.json();
    assert.deepEqual(unavailable, [1234]);
    assert.equal(games.length, 1);
    assert.equal(games[0].tapes.length, 2);
    assert.equal(more, true);
});

test("ZX-Art requires a matching ZXDB ID and explicit distribution permission", async t => {
    const prod = { id: 7, importIds: { zxdb: "4965" }, releasesIds: [8], legalStatus: "unknown" };
    t.mock.method(globalThis, "fetch", async url => {
        if (url.includes("zxinfo.dk")) return Response.json(entry);
        return Response.json({ responseData: { zxProd: [prod] } });
    });
    assert.equal((await request("tape/4965/art")).status, 404);
    prod.legalStatus = "allowed";
    prod.importIds.zxdb = "42";
    assert.equal((await request("tape/4965/art")).status, 404);
    assert.equal(fetch.mock.callCount(), 4);
});
