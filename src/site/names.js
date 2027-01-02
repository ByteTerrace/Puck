// How the website writes the name of a world, as `SiteNames.title_of` does it in Puck.
const titles = new Map([['humblegamingbrick', 'humble-gaming-brick'], ['humblegamingdeck', 'humble-gaming-deck']]);
export const titleOf = name => titles.get(name) ?? name;
