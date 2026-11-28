import type { ExtensionAPI } from "@mariozechner/pi-coding-agent";

export default async function (pi: ExtensionAPI) {
	if (process.platform !== "win32") return;

	// Resolve the modern host API at runtime; Knowmore also supports older Pi hosts.
	const host = "@earendil-works/pi-coding-agent";
	const backend = await import(host).catch((error) => {
		if (error.code === "ERR_MODULE_NOT_FOUND" || error.code === "MODULE_NOT_FOUND") return undefined;
		throw error;
	});
	if (!backend?.createLocalPowerShellOperations) return;

	const operations = backend.createLocalPowerShellOperations();
	pi.on("user_bash", () => ({ operations }));
}
