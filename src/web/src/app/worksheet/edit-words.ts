// The words the worksheet says when lines and fields change (WS-06).

/** "a", "a and b", "a, b and c". */
export function andList(names: readonly string[]): string {
  return names.length < 2
    ? (names[0] ?? '')
    : `${names.slice(0, -1).join(', ')} and ${names.at(-1) ?? ''}`;
}

/** "a", "a or b", "a, b or c". */
export function orList(names: readonly string[]): string {
  return names.length < 2
    ? (names[0] ?? '')
    : `${names.slice(0, -1).join(', ')} or ${names.at(-1) ?? ''}`;
}

/** Field names as said: "a Charge field", "Charge and Rental month fields". */
export function fieldNames(names: readonly string[]): string {
  return names.length === 1
    ? `a ${names[0] ?? ''} field`
    : `${names.slice(0, -1).join(', ')} and ${names.at(-1) ?? ''} fields`;
}
