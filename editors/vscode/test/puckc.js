// The compiler that the tests ask. It is named by who runs them: the seed of the checkout is made of other sources.
const fs = require('node:fs');
const path = require('node:path');

const named = process.env.PUCKC;
if (!named || !path.isAbsolute(named) || !fs.existsSync(named)) {
  throw new Error(`PUCKC has to be the absolute path of a puckc made of this checkout, and is ${JSON.stringify(named ?? null)}`);
}

module.exports = named;
