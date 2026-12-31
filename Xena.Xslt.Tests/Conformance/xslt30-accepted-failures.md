# XSLT 3.0 (`xslt30-test`): failing cases

Basic processor (no streaming, schema awareness or backwards compatibility claimed): 8,618 of 8,647 applicable cases
pass, 29 fail (2026-12-31; phoxtrot, of which this is a port, fails 7).

Every failing case is named here in backticks under a heading with its status and reason. `XSLT30Test` fails on any
failing case that is not named here (switch that off with `XSLT30_CHECK_ACCEPTED=false`), so a regression is loud
and a newly accepted failure needs a written reason. Remove an entry when its case passes. Status **Open** means
winnable later; **Accepted** means a decision not to.

### `collection-006`, `document-2401`, `document-2402`
**Status:** Accepted (same decision as go-xslt).
`xsl:strip-space` must apply per package to the documents loaded through `fn:collection`, `document()` and
`fn:doc`. That means carrying a "current package" identity through every one of those calls down to the resolver,
a large change for three tests; go-xslt declines it for the same reason.

### `unparsed-text-2002`, `unparsed-text-2003`
**Status:** Accepted (offline only).
Both read live pages from www.w3.org. The harness never fetches network resources, so that a result never depends
on the network; the resource is unavailable (FOUT1170, resp. `unparsed-text-available` returns false). go-xslt
accepts the same two offline and passes them with its network switch on.

### `base-uri-052`
**Status:** Accepted.
Needs XInclude (the expected base URIs are those of included elements). XInclude is a separate specification and
XSLT 3.0 does not require it. go-xslt accepts the same case.

### `copy-1221`
**Status:** Accepted.
`xsl:copy-of` with `copy-namespaces="no"`: the copied `aa` element still carries the namespace
`a=http://www.a.com/` of its original parent, which the expected result (changed in 2019) leaves to namespace fixup
alone. go-xslt accepts `copy-1220` and `copy-1221` for the same reason: the only fix found there loses more cases
than it gains. `copy-1220` passes here.

### `xml-version-012`, `xml-version-023`, `xml-version-024`, `xml-version-025`, `xml-version-026`, `xml-version-027`, `xml-version-028`, `xml-version-029`, `xml-version-030`, `xml-version-031`, `xml-version-032`, `xml-version-035`, `xml-version-037`, `xml-version-039`, `xml-version-042`, `catalog-004`, `catalog-006`, `catalog-007`, `catalog-012`
**Status:** Open (Xena.XPath).
The documents use names that XML 1.1 and XML 1.0 fifth edition allow but the System.Xml reader refuses, because it checks
names by the rules of XML 1.0 fourth edition (`ĳ` U+0133, `͆` U+0346). The parser is that of Xena.XPath; its fix is under
way there, and these cases pass once Xena.Xslt references the version that has it. The catalog cases read
`xml-version-012.xsl` through `doc()`.

### `date-018`
**Status:** Accepted (the case has expired).
It asserts that `xs:dateTime('2026-12-23T13:13:00') <= current-dateTime()` is false, which held until that day. Since
then the right answer is true, and that is what the processor returns.
