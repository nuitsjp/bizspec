import { build } from "vite";
import { fileURLToPath } from "node:url";

const root = fileURLToPath(new URL(".", import.meta.url));
for (const mode of ["viewer", "dev"]) {
  await build({
    root,
    configFile: false,
    logLevel: "warn",
    build: {
      target: "es2022",
      outDir: process.argv[2] ?? fileURLToPath(new URL("../../out/viewer", import.meta.url)),
      emptyOutDir: false,
      lib: {
        entry: "src/" + mode + ".ts",
        formats: ["iife"],
        name: "BizSpec",
        fileName: () => "spec-" + mode + ".js",
        cssFileName: "spec-" + mode,
      },
    },
  });
}
