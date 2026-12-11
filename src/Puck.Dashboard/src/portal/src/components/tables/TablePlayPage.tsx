import { useMemo } from "react";
import { resolveOfficial } from "../../official/officialBase";
import { TablePlay } from "./TablePlay";

/**
 * The play page's entry: resolves the official content root from Vite's own env, as `WorldStudio.tsx` does for the
 * studio, and names the table from the path (`/play/<table>`, Crazy Eights when it names none). Like that file it is a
 * thin wrapper nothing else imports and no test requires, since a literal `import.meta` token breaks the Node test
 * harness the instant anything requires the module; the page itself is `TablePlay.tsx`.
 */
export function TablePlayPage() {
  const official = useMemo(() => resolveOfficial(import.meta.env), []);
  const table = location.pathname.split("/").filter((part) => part.length > 0)[1] ?? "crazy-eights";

  return <TablePlay official={official} table={table} />;
}

export default TablePlayPage;
