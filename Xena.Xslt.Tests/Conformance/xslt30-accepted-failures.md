# XSLT 3.0 (`xslt30-test`): failing cases

Basic processor (no streaming, schema awareness or backwards compatibility claimed): 8,639 of 8,647 applicable cases
pass, 8 fail (2026-12-31; phoxtrot, of which this is a port, fails 7).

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

### `date-018`
**Status:** Accepted (the case has expired).
It asserts that `xs:dateTime('2026-12-23T13:13:00') <= current-dateTime()` is false, which held until that day. Since
then the right answer is true, and that is what the processor returns.
