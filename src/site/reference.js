const topics = document.querySelector('#topics');
const search = topics.querySelector('input');
const links = [...topics.querySelectorAll('.sections a')];
const headings = links.map(link => document.getElementById(link.hash.slice(1)));
const status = topics.querySelector('[role=status]');
search.hidden = false;
search.addEventListener('input', () => {
  const words = search.value.toLowerCase().trim().split(/\s+/);
  for (const link of links) {
    const label = link.textContent.toLowerCase();
    link.hidden = !words.every(word => label.includes(word));
  }
  status.hidden = links.some(link => !link.hidden);
  topics.scrollTop = 0;
});
search.addEventListener('keydown', event => {
  if (event.key === 'Enter') links.find(link => !link.hidden)?.click();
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
