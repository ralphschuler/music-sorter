import { test } from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { chromium } from "playwright";
import { supported, plan, separate, copy } from "./engine.js";

test("capability and brand gate", () => {
  const win = {
    location: { protocol: "https:" },
    isSecureContext: true,
    showDirectoryPicker() {},
    navigator: {
      userAgentData: { mobile: false, platform: "Windows", brands: [] },
    },
  };
  for (const brand of [
    "Safari",
    "Firefox",
    "Chromium",
    "Opera",
    "Google Chrome",
    "Microsoft Edge",
  ]) {
    win.navigator.userAgentData.brands = [{ brand }];
    assert.equal(
      supported(win),
      ["Google Chrome", "Microsoft Edge"].includes(brand),
    );
  }
  win.navigator.userAgentData.mobile = true;
  assert.equal(supported(win), false);
  win.navigator.userAgentData.mobile = false;
  win.location.protocol = "http:";
  assert.equal(supported(win), false);
  win.location.protocol = "https:";
  delete win.showDirectoryPicker;
  assert.equal(supported(win), false);
});

test("reject overlap, traversal and occupied targets", async () => {
  await assert.rejects(
    separate({ isSameEntry: () => false, resolve: () => ["nested"] }, {}),
    /separate/,
  );
  assert.throws(() => plan([], "../{title}"));
  const track = {
    hash: "a".repeat(64),
    ext: ".wav",
    tags: { title: "../a\\b" },
  };
  assert.equal(plan([track], "{title}")[0].path, ".._a_b.wav");
  await assert.rejects(
    copy(
      { keys: () => ["EXISTING.wav"] },
      {
        handle: { getFile: () => new Blob() },
        path: "existing.wav",
        hash: "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
      },
    ),
    /Destination exists/,
  );
});

test("static entry, unsupported view, recursive scan and verified export", async (t) => {
  const browser = await chromium.launch({
    executablePath: process.env.CHROMIUM,
  });
  t.after(() => browser.close());
  const page = await browser.newPage();
  page.setDefaultTimeout(5000);
  page.on("pageerror", (e) => console.error(e));
  await page.route("**/*", async (route) => {
    const path = new URL(route.request().url()).pathname;
    if (!["/app/", "/app/bundle.js"].includes(path)) return route.abort();
    const js = path.endsWith(".js");
    await route.fulfill({
      contentType: js ? "text/javascript" : "text/html",
      body: await readFile("../site/app/" + (js ? "bundle.js" : "index.html")),
    });
  });
  const missing = await page.addInitScript(() => {
    Object.defineProperty(window, "showDirectoryPicker", {
      value: undefined,
      writable: true,
      configurable: true,
    });
  });
  await page.goto("https://local.test/app/");
  assert.equal(await page.isVisible("#unsupported"), true);
  assert.equal(
    await page.locator("#unsupported a").getAttribute("href"),
    "../#builds",
  );
  await missing?.remove?.();
  await page.addInitScript(() => {
    Object.defineProperty(navigator, "userAgentData", {
      value: {
        mobile: false,
        platform: "Linux",
        brands: [{ brand: "Google Chrome" }],
      },
    });
    window.showDirectoryPicker = async ({ mode }) => {
      const root = await navigator.storage.getDirectory();
      return root.getDirectoryHandle(mode === "read" ? "input" : "output", {
        create: true,
      });
    };
  });
  await page.reload();
  const keyName = "music-sorter:acoustid:application-key";
  const readKey = () => page.evaluate((k) => localStorage.getItem(k), keyName);
  for (const key of ["fixture-first", "fixture-replacement"]) {
    await page.click("#settings summary");
    await page.fill("#api-key", key);
    assert.notEqual(await readKey(), key);
    await page.click("#save-key");
    assert.equal(await page.inputValue("#api-key"), "");
    await page.reload();
    assert.equal(await readKey(), key);
    assert.equal(await page.inputValue("#api-key"), "");
    assert.match(await page.textContent("#key-status"), /Key saved/);
    assert.equal(await page.locator("#profiles option").count(), 1);
  }
  await page.click("#settings summary");
  await page.click("#delete-key");
  await page.reload();
  assert.equal(await readKey(), null);
  assert.match(await page.textContent("#key-status"), /No key saved/);
  const original = await page.evaluate(async () => {
    const dir = await (
      await showDirectoryPicker({ mode: "read" })
    ).getDirectoryHandle("nested", { create: true });
    const frame = (id, s) =>
      id + "\0\0\0" + String.fromCharCode(s.length + 1) + "\0\0\0" + s;
    const tags =
      frame("TPE1", "Local Artist") +
      frame("TALB", "Album") +
      frame("TIT2", "Song");
    const files = [];
    for (const [name, n] of [
      ["a", 1],
      ["b", 1],
      ["c", 2],
    ]) {
      const data =
        "ID3\x03\0\0\0\0\0" +
        String.fromCharCode(tags.length) +
        tags +
        "\0".repeat(4096) +
        n;
      const handle = await dir.getFileHandle(name + ".mp3", { create: true });
      const stream = await handle.createWritable();
      await stream.write(data);
      await stream.close();
      files.push(data);
    }
    return files;
  });
  for (const id of ["add", "out", "scan"]) await page.click("#" + id);
  await page.waitForSelector("tbody tr");
  const preview = await page.innerText("tbody");
  assert.match(preview, /Duplicate/);
  assert.equal(preview.match(/Variant/g)?.length, 2);
  assert.match(preview, /Local Artist\/Album\/Song~/);
  await page.click("#sort");
  await page.waitForFunction(() =>
    /verified copies/.test(document.querySelector("output").textContent),
  );
  assert.match(await page.innerText("output"), /^2 verified copies/);
  const files = await page.evaluate(async () => {
    async function contents(dir) {
      const data = [];
      for await (const h of dir.values()) {
        if (h.kind === "directory") data.push(...(await contents(h)));
        else data.push(await (await h.getFile()).text());
      }
      return data.sort();
    }
    return Promise.all(
      ["read", "readwrite"].map(async (mode) =>
        contents(await showDirectoryPicker({ mode })),
      ),
    );
  });
  assert.deepEqual(files[0], original);
  assert.deepEqual(files[1], [original[0], original[2]]);
});
