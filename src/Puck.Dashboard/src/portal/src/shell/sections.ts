export type Section = "audit" | "data" | "studio" | "docs" | "play";

export function sectionFromLocation({ hostname, pathname }: Pick<Location, "hostname" | "pathname">): Section {
  if (pathname === "/docs" || pathname.startsWith("/docs/") || (pathname === "/" && hostname.startsWith("docs."))) return "docs";
  if (pathname === "/play" || pathname.startsWith("/play/")) return "play";
  if (pathname === "/audit" || pathname.startsWith("/audit/")) return "audit";
  if (pathname === "/data" || pathname.startsWith("/data/")) return "data";
  return "studio";
}

export function sectionPath(section: Section, hostname: string): string {
  if (section === "studio") return hostname.startsWith("puck.") ? "/" : "/puck";
  if (section === "docs") return hostname.startsWith("docs.") ? "/" : "/docs";
  if (section === "play") return "/play/crazy-eights";
  return `/${section}`;
}

/** Whether a section needs a signed-in account to show anything. */
export function sectionRequiresAccount(section: Section): boolean {
  return section === "audit" || section === "data";
}
