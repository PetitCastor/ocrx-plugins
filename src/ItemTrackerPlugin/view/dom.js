// The one way the view makes a node: text goes in through textContent, never as markup, because item
// names come off the screen and out of the game's files.

/**
 * @param {Document} doc the document to create the node with
 * @param {string} tag
 * @param {string} [className]
 * @param {unknown} [text] set as textContent when given
 */
export function el(doc, tag, className, text) {
  const node = doc.createElement(tag);
  if (className) node.className = className;
  if (text !== undefined && text !== null) node.textContent = String(text);
  return node;
}
