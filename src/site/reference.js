const topics = document.querySelector('#topics');
const search = topics.querySelector('input');
const links = [...topics.querySelectorAll('.sections a')];
const headings = links.map(link => document.getElementById(link.hash.slice(1)));
const status = topics.querySelector('[role=status]');
// The generator writes the article as siblings. Stop at the next heading so
// a match in a subsection takes the reader there, not to its parent chapter.
const sections = links.map((link, i) => {
  const title = link.textContent.toLowerCase();
  let body = '';
  for (let node = headings[i].nextElementSibling; node && !/^H[1-6]$/.test(node.tagName); node = node.nextElementSibling) {
    body += ' ' + node.textContent;
  }
  return { link, title, text: title + body.toLowerCase() };
});
const list = topics.querySelector('.sections');
search.hidden = false;
search.addEventListener('input', () => {
  const words = search.value.toLowerCase().trim().split(/\s+/);
  const titles = [], bodies = [];
  for (const { link, title, text } of sections) {
    if (words.every(word => title.includes(word))) titles.push(link);
    else if (words.every(word => text.includes(word))) bodies.push(link);
  }
  // Keep links and headings in document order for scroll tracking.
  list.replaceChildren(...titles, ...bodies);
  status.hidden = !!list.firstElementChild;
  topics.scrollTop = 0;
});
search.addEventListener('keydown', event => {
  if (event.key === 'Enter' && !event.isComposing) {
    event.preventDefault();
    list.firstElementChild?.click();
  }
});

// Track the chapter while reading without moving the document or disturbing a search.
let active;
function highlight() {
  const top = parseFloat(getComputedStyle(document.documentElement).scrollPaddingTop);
  let start = 0, end = headings.length;
  while (start < end) {
    const middle = Math.floor((start + end) / 2);
    if (headings[middle].getBoundingClientRect().top <= top + 2) start = middle + 1;
    else end = middle;
  }
  const link = links[start - 1];
  if (active === link) return;
  active?.removeAttribute('aria-current');
  active = link;
  if (!link) return;
  link.setAttribute('aria-current', 'location');
  if (search.value || topics.contains(document.activeElement) || !topics.clientHeight) return;
  const box = link.getBoundingClientRect();
  if (box.top < topics.querySelector('.index').getBoundingClientRect().bottom || box.bottom > innerHeight) {
    topics.scrollTop += box.top - innerHeight / 2;
  }
}
addEventListener('scroll', highlight, { passive: true });
addEventListener('resize', highlight);
highlight();
