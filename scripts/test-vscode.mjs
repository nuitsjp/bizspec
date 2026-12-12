import { spawnSync } from "node:child_process";
import { dll } from "./viewer-session.mjs";

const appHost = dll.replace(/\.dll$/i, process.platform === "win32" ? ".exe" : "");
const test = spawnSync(process.execPath, [
  process.env.npm_execpath, "--prefix", "extensions/bizspec-vscode", "test",
], {
  stdio: "inherit",
  windowsHide: true,
  env: { ...process.env, BIZSPEC_TEST_EXE: appHost },
});

if (test.error) throw test.error;
process.exitCode = test.status ?? 1;
