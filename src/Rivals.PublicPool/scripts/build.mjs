import { copyFile, mkdir, readFile } from "node:fs/promises";

await mkdir(new URL("../dist/server/", import.meta.url), { recursive: true });
await mkdir(new URL("../dist/.openai/", import.meta.url), { recursive: true });
await copyFile(new URL("../worker/index.js", import.meta.url), new URL("../dist/server/index.js", import.meta.url));
await copyFile(new URL("../.openai/hosting.json", import.meta.url), new URL("../dist/.openai/hosting.json", import.meta.url));

const source = await readFile(new URL("../dist/server/index.js", import.meta.url));
const { default: worker } = await import(`data:text/javascript;base64,${source.toString("base64")}`);
if (typeof worker?.fetch !== "function") throw new Error("The deployment needs an ESM fetch handler.");
