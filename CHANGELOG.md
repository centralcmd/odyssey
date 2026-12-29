# Changelog

All notable changes to this project are documented here. The format is maintained
automatically by [release-please](https://github.com/googleapis/release-please) from
[Conventional Commits](https://www.conventionalcommits.org/), and the project follows
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

Entries start at 0.16.0; releases before it are recorded only in the
[GitHub tags](https://github.com/centralcmd/odyssey/tags).

## [0.63.0](https://github.com/centralcmd/odyssey/compare/v0.62.0...v0.63.0) (2026-12-29)


### Features

* **core:** raise the news feed body cap to 100 MiB ([#800](https://github.com/centralcmd/odyssey/issues/800)) ([cb42e00](https://github.com/centralcmd/odyssey/commit/cb42e00bcb87a82e8daeba2da3e9784accd1433f))
* let the edit contract dialog set when a contract was added ([#793](https://github.com/centralcmd/odyssey/issues/793)) ([8424919](https://github.com/centralcmd/odyssey/commit/8424919669bb92cd6a1ae2f5479b9e3346bd84e3))
* store document details once per file and edit them everywhere ([#797](https://github.com/centralcmd/odyssey/issues/797)) ([b0fb061](https://github.com/centralcmd/odyssey/commit/b0fb06113a02a77cbf96bcbc2698fe61990983cb))


### Bug Fixes

* **client:** draw the timeline's origin once and mark dates required ([#799](https://github.com/centralcmd/odyssey/issues/799)) ([780de86](https://github.com/centralcmd/odyssey/commit/780de8618469129136b042cbe5e99e7298bf8731))
* **client:** give party tile titles the same colour as other tiles ([#795](https://github.com/centralcmd/odyssey/issues/795)) ([70c426c](https://github.com/centralcmd/odyssey/commit/70c426cbd0e6c8855b1e63725fd194d8860efadf))
* **client:** match alias tiles and upload list to the design system ([#801](https://github.com/centralcmd/odyssey/issues/801)) ([59c6dcd](https://github.com/centralcmd/odyssey/commit/59c6dcd59b132a74546f2437b76e859afedfff14))
* **client:** stop clipping the small line under a tile title ([#798](https://github.com/centralcmd/odyssey/issues/798)) ([def9e96](https://github.com/centralcmd/odyssey/commit/def9e96967ba7887b17d4602ad6180141c76a1db))
* **core:** bound the memory and time of parsing any news feed ([#802](https://github.com/centralcmd/odyssey/issues/802)) ([e563bb3](https://github.com/centralcmd/odyssey/commit/e563bb3211d0ee2c21a1f7dc816254a50de30028))

## [0.62.0](https://github.com/centralcmd/odyssey/compare/v0.61.2...v0.62.0) (2026-12-28)


### Features

* **client:** download a podcast episode from its card menu ([#786](https://github.com/centralcmd/odyssey/issues/786)) ([41b3c81](https://github.com/centralcmd/odyssey/commit/41b3c81730621fd831f116101d9e0c26a213970a))
* create a contract's expected payments ahead of time ([#790](https://github.com/centralcmd/odyssey/issues/790)) ([78803f2](https://github.com/centralcmd/odyssey/commit/78803f2b021d205630a3d58c94709d085ac8332a))


### Bug Fixes

* **client:** left-align the selected value in dropdown fields ([#788](https://github.com/centralcmd/odyssey/issues/788)) ([98120fb](https://github.com/centralcmd/odyssey/commit/98120fbeda2f61379f18f755aea13cdbf3d3e47a))
* **client:** show the dropdown arrow and drop the book dialog's dividers ([#789](https://github.com/centralcmd/odyssey/issues/789)) ([8b342c4](https://github.com/centralcmd/odyssey/commit/8b342c44ac77babb72d3209f3c95782ba8715acb))

## [0.61.2](https://github.com/centralcmd/odyssey/compare/v0.61.1...v0.61.2) (2026-12-22)


### Bug Fixes

* **client:** keep a term series in its own currency ([dbc4baf](https://github.com/centralcmd/odyssey/commit/dbc4baf31a179257016259e50c85bb5fbb00e552))
* **client:** show empty record sections without a card frame ([c99d79a](https://github.com/centralcmd/odyssey/commit/c99d79a360f0787832144e63d398b023d7121007))
* **client:** start new amounts in the user's default currency ([443cd44](https://github.com/centralcmd/odyssey/commit/443cd444d897f9a01a4e5332d6c712322609b8a4))

## [0.61.1](https://github.com/centralcmd/odyssey/compare/v0.61.0...v0.61.1) (2026-12-22)


### Bug Fixes

* **core:** count a net credit on an expense tag as less spending ([#769](https://github.com/centralcmd/odyssey/issues/769)) ([8bef6a9](https://github.com/centralcmd/odyssey/commit/8bef6a9793a1421693584e99b47c2a6034988c28))

## [0.61.0](https://github.com/centralcmd/odyssey/compare/v0.60.0...v0.61.0) (2026-12-17)


### Features

* **client:** temperature range band in the weather history card ([#755](https://github.com/centralcmd/odyssey/issues/755)) ([df04974](https://github.com/centralcmd/odyssey/commit/df049741956b699a27c747bb6c75aac38d38d900))
* **client:** weather point record uses the dashboard widgets and tiles ([#757](https://github.com/centralcmd/odyssey/issues/757)) ([107a9fa](https://github.com/centralcmd/odyssey/commit/107a9fa5c12de33bff478ab5ebb6a0b21b5b52f8))

## [0.60.0](https://github.com/centralcmd/odyssey/compare/v0.59.0...v0.60.0) (2026-12-15)


### Features

* add met alerts, sun, moon and air-quality feeds to weather points ([#701](https://github.com/centralcmd/odyssey/issues/701)) ([946144f](https://github.com/centralcmd/odyssey/commit/946144fbbdf37eb2043a074599b84dc628ae7d94))
* add the aggregated weather history read and its dashboard card ([#713](https://github.com/centralcmd/odyssey/issues/713)) ([3be5e59](https://github.com/centralcmd/odyssey/commit/3be5e5919c1b0a8dfda67ddc455be852eeecec5c))
* **client:** show each weather warning as its own alert ([#714](https://github.com/centralcmd/odyssey/issues/714)) ([a364498](https://github.com/centralcmd/odyssey/commit/a3644985f59d23e5ab54ba3d295bfdb6df7114ea))
* **dtos:** raise the exchange-rate history code cap to 32 ([#711](https://github.com/centralcmd/odyssey/issues/711)) ([73560d6](https://github.com/centralcmd/odyssey/commit/73560d687260f97b41b591213628919263a23679))
* **dtos:** raise the instrument-price history cap to 32 ([#712](https://github.com/centralcmd/odyssey/issues/712)) ([7cab360](https://github.com/centralcmd/odyssey/commit/7cab3603097798db992edb2c24de3942ca2bc959))
* hourly air quality in the weather history card ([#720](https://github.com/centralcmd/odyssey/issues/720)) ([c92cf0e](https://github.com/centralcmd/odyssey/commit/c92cf0ea39abc512842a632afe86a307dea5f739))
* hourly measured weather from Frost ([#736](https://github.com/centralcmd/odyssey/issues/736)) ([6e66be5](https://github.com/centralcmd/odyssey/commit/6e66be51af3edfa8b04672a525a185c8bc109b66))


### Bug Fixes

* **client:** clear the task import announcement after a failure ([#730](https://github.com/centralcmd/odyssey/issues/730)) ([bb40ec4](https://github.com/centralcmd/odyssey/commit/bb40ec470c6003738d52c44db69e650edbcdb353))
* **client:** keep every chart y-axis tick label distinct ([#749](https://github.com/centralcmd/odyssey/issues/749)) ([2bff8ee](https://github.com/centralcmd/odyssey/commit/2bff8ee4127795273141f5e7f0e93e445e288719))
* **client:** re-read a page's tags when a dialog with inline-created tags closes ([#754](https://github.com/centralcmd/odyssey/issues/754)) ([de20295](https://github.com/centralcmd/odyssey/commit/de20295a1ad7760bdcc4c6c597fcabe5eb62e858))
* **client:** read the calendar export window from the import limits ([#752](https://github.com/centralcmd/odyssey/issues/752)) ([4cfd724](https://github.com/centralcmd/odyssey/commit/4cfd724b0d3a6f9dfeafa4c2d34f5d3b1db68180))
* **client:** return focus to the activated menu's own trigger ([#750](https://github.com/centralcmd/odyssey/issues/750)) ([5995ca4](https://github.com/centralcmd/odyssey/commit/5995ca468486998759199141ee98e257ba85f375)), closes [#544](https://github.com/centralcmd/odyssey/issues/544)
* **client:** sync chart card and delta overflow rules from the design system ([#746](https://github.com/centralcmd/odyssey/issues/746)) ([32fbdda](https://github.com/centralcmd/odyssey/commit/32fbddadb9e2b7f8fc05aedf634fa7f7ba0fe13c)), closes [#481](https://github.com/centralcmd/odyssey/issues/481)
* make the e2e tier pass on the release pr ([#744](https://github.com/centralcmd/odyssey/issues/744)) ([c21f49c](https://github.com/centralcmd/odyssey/commit/c21f49c1b4cfbd0cc068af99cec6da92f7f98035))


### Refactoring

* address the [#730](https://github.com/centralcmd/odyssey/issues/730) review nits ([#731](https://github.com/centralcmd/odyssey/issues/731)) ([00234af](https://github.com/centralcmd/odyssey/commit/00234af9811be7cfd9533808d2a6140a875bf65e)), closes [#718](https://github.com/centralcmd/odyssey/issues/718)
* **client:** group loose pages into folders and name every routed page *Page ([#737](https://github.com/centralcmd/odyssey/issues/737)) ([e328ec7](https://github.com/centralcmd/odyssey/commit/e328ec78360ec15ff0e503dbcf8de5db5938f840))
* **client:** read render interactivity instead of calling OperatingSystem.IsBrowser() ([#743](https://github.com/centralcmd/odyssey/issues/743)) ([64da206](https://github.com/centralcmd/odyssey/commit/64da206e6e0a97288fb47971012291d2b0e4339d))
* **client:** remove unused term-chart, delta and weather css rules ([#745](https://github.com/centralcmd/odyssey/issues/745)) ([412dada](https://github.com/centralcmd/odyssey/commit/412dadaff783b01ddf0bdb408c04c45a71d319e3))
* **client:** share the help/error aria-describedby rule across ods fields ([#747](https://github.com/centralcmd/odyssey/issues/747)) ([cc7fea8](https://github.com/centralcmd/odyssey/commit/cc7fea89dd4d7e1965343fbd0ad999dfb88908b0))
* consolidate duplicated code into reusable components ([#723](https://github.com/centralcmd/odyssey/issues/723)) ([ae3946b](https://github.com/centralcmd/odyssey/commit/ae3946bc8e69ddfc1ff4fffebec462a8647e4a9e))
* **dtos:** drop the calendar client's zone-less overloads and status-losing series read ([#753](https://github.com/centralcmd/odyssey/issues/753)) ([3b07c2b](https://github.com/centralcmd/odyssey/commit/3b07c2bda7e7c1244e1e6fd245dee172424a155b)), closes [#532](https://github.com/centralcmd/odyssey/issues/532)
* finish the high-value items of the code-quality audit ([#735](https://github.com/centralcmd/odyssey/issues/735)) ([205feaa](https://github.com/centralcmd/odyssey/commit/205feaab8d8e9dceddd4b5519437406b942a293f))
* pay down maintainability quick wins from the static review ([#721](https://github.com/centralcmd/odyssey/issues/721)) ([f0cd33d](https://github.com/centralcmd/odyssey/commit/f0cd33d7bc88083f4ab6992dddb70a51501e65a8))
* remove dead and test-only code ([#722](https://github.com/centralcmd/odyssey/issues/722)) ([6fc13f2](https://github.com/centralcmd/odyssey/commit/6fc13f2eebe56193261359a559c0fe18c59dd9b7))
* state the remaining history comments as current rationale ([#741](https://github.com/centralcmd/odyssey/issues/741)) ([c517296](https://github.com/centralcmd/odyssey/commit/c51729684b4ce2562af4a708716a8b1ffb170c2e))
* trim changelog comments to the current rationale ([#738](https://github.com/centralcmd/odyssey/issues/738)) ([b598835](https://github.com/centralcmd/odyssey/commit/b598835de8f1e5b6307afa3ce861836c58f007fc))

## [0.59.0](https://github.com/centralcmd/odyssey/compare/v0.58.0...v0.59.0) (2026-12-11)


### Features

* **client:** give each module its own dashboard and retire the internet module ([#691](https://github.com/centralcmd/odyssey/issues/691)) ([72a6ede](https://github.com/centralcmd/odyssey/commit/72a6edeb2d51e208d74a91d4610443f5ec23a078))
* **client:** move the background jobs overview into job rows and the run history ([#700](https://github.com/centralcmd/odyssey/issues/700)) ([7293ad2](https://github.com/centralcmd/odyssey/commit/7293ad2de5c96d4b82b960cbff4e20ad07b7c0d4))
* **client:** move the files page to the system module ([#693](https://github.com/centralcmd/odyssey/issues/693)) ([a4ce795](https://github.com/centralcmd/odyssey/commit/a4ce795619e2a14130b8ec0bffe5164653eeb877))
* **client:** one rail divider and a new library order ([#692](https://github.com/centralcmd/odyssey/issues/692)) ([bb5b704](https://github.com/centralcmd/odyssey/commit/bb5b704c376eeb0c9a776bb5e491d770bf6bb784))
* **client:** remove the light/dark toggle from the nav rail ([#697](https://github.com/centralcmd/odyssey/issues/697)) ([7918c6c](https://github.com/centralcmd/odyssey/commit/7918c6cc0bb3c3ea46970588060c985cd593ae7f))
* **client:** show the run history's started range like the photo library's ([#702](https://github.com/centralcmd/odyssey/issues/702)) ([ad48824](https://github.com/centralcmd/odyssey/commit/ad488247dcd3226289ca49b5b896a3fe6035a203))
* **client:** split background jobs into a jobs table and a run history page ([#698](https://github.com/centralcmd/odyssey/issues/698)) ([6fd81ea](https://github.com/centralcmd/odyssey/commit/6fd81ea78010070986254a7ca4880517a457a5ff))
* let a feed mark new items read and track new podcast episodes ([#689](https://github.com/centralcmd/odyssey/issues/689)) ([5785b96](https://github.com/centralcmd/odyssey/commit/5785b96f4762d0aa50887dd67af312766ecc1966))
* let the dashboard feed card choose its number of articles, text length and age in hours ([#694](https://github.com/centralcmd/odyssey/issues/694)) ([c6bbfbb](https://github.com/centralcmd/odyssey/commit/c6bbfbb5d186ec2a7cf88cd5caa122e3bebeda81))

## [0.58.0](https://github.com/centralcmd/odyssey/compare/v0.57.0...v0.58.0) (2026-12-08)


### Features

* chart instrument prices over time on the dashboard ([#681](https://github.com/centralcmd/odyssey/issues/681)) ([bc1102f](https://github.com/centralcmd/odyssey/commit/bc1102fa1f05a3188f4a032cd1a431c955ca8276))
* **client:** add the dashboard feed card ([#687](https://github.com/centralcmd/odyssey/issues/687)) ([7e5ea84](https://github.com/centralcmd/odyssey/commit/7e5ea848fef363a49a48160b66cc2efc65e7a025))
* **client:** allocation donuts currency setting ([#677](https://github.com/centralcmd/odyssey/issues/677)) ([e070866](https://github.com/centralcmd/odyssey/commit/e0708667d6f78cfbe40bfc1d77ad30d89e1690e2))
* **client:** choose the exchange-rate card's resolution and move its foot into an info tooltip ([#673](https://github.com/centralcmd/odyssey/issues/673)) ([da6a540](https://github.com/centralcmd/odyssey/commit/da6a54044175b0886911199e80b22af877d299b9))
* **client:** give the dashboard's asset and liability allocations their own currency ([#685](https://github.com/centralcmd/odyssey/issues/685)) ([2082850](https://github.com/centralcmd/odyssey/commit/2082850ee05449f4c3223c83e395362a82e01ca1))
* **client:** let the exchange-rate card choose its base currency ([#672](https://github.com/centralcmd/odyssey/issues/672)) ([504d62f](https://github.com/centralcmd/odyssey/commit/504d62f2bc249ac4b24131248924e6bb5afa9e72))
* **client:** move the exchange-rate card's change/value choice into its settings ([#670](https://github.com/centralcmd/odyssey/issues/670)) ([047c43a](https://github.com/centralcmd/odyssey/commit/047c43a6c8fb1e70537ac0ca70a21d56f7b69c1d))
* **client:** net worth chart info button and currency choice ([#674](https://github.com/centralcmd/odyssey/issues/674)) ([3d219e4](https://github.com/centralcmd/odyssey/commit/3d219e4641fcb85c5d0a50ba32a1a6a6acea58ea))
* **client:** simplify the dashboard weather card's header ([#675](https://github.com/centralcmd/odyssey/issues/675)) ([398cbc8](https://github.com/centralcmd/odyssey/commit/398cbc8c041a552fba567250501711b4cfd7cd47))
* dashboard budget card with budget totals endpoint ([#686](https://github.com/centralcmd/odyssey/issues/686)) ([043aeec](https://github.com/centralcmd/odyssey/commit/043aeecc5ced86bf65db2d5d0a0e94c204f7b9aa))
* mark a whole feed read or unread and extract its full articles ([#678](https://github.com/centralcmd/odyssey/issues/678)) ([ecc0d95](https://github.com/centralcmd/odyssey/commit/ecc0d952aa5afba89252d29c16c2764fe88cefbe))
* weather card day measures, now in the head, and a tile settings dialog ([#680](https://github.com/centralcmd/odyssey/issues/680)) ([40f1c79](https://github.com/centralcmd/odyssey/commit/40f1c7900d3a92e022051bb5b0e0e930adb8c2f9))


### Bug Fixes

* **client:** announce a failed allocation fetch on the first dashboard load ([#679](https://github.com/centralcmd/odyssey/issues/679)) ([998fdce](https://github.com/centralcmd/odyssey/commit/998fdce633973368d0bdc51774763d3f75945d80))
* **client:** give the instruments newest-price tile the overview background ([#683](https://github.com/centralcmd/odyssey/issues/683)) ([ab1c385](https://github.com/centralcmd/odyssey/commit/ab1c385493360ce33252c7c6217c45c5e4598844))
* **client:** keep paused feeds under a full status filter and colour their chip amber ([#676](https://github.com/centralcmd/odyssey/issues/676)) ([eac1849](https://github.com/centralcmd/odyssey/commit/eac18492d045aa5002bd1959f56dfcbbe4807268))
* **client:** keep the currency select closed when a dialog focuses it ([#682](https://github.com/centralcmd/odyssey/issues/682)) ([7a3eb35](https://github.com/centralcmd/odyssey/commit/7a3eb3563fa77eebf334ee036954d3c4b077eb73))


### Refactoring

* **client:** drop the allocation donuts from the accounts overview ([#684](https://github.com/centralcmd/odyssey/issues/684)) ([19c3b35](https://github.com/centralcmd/odyssey/commit/19c3b352405f5a2378358404128d6b266e80205c))

## [0.57.0](https://github.com/centralcmd/odyssey/compare/v0.56.0...v0.57.0) (2026-12-07)


### ⚠ BREAKING CHANGES

* PUT /api/locations/{id}/weather-point, the weatherPoint and weatherPointDistanceKm fields on locations, linkedLocationCount and the LinkedLocationCount sort are removed; reads carry the nearest match instead.

### Features

* **client:** draw weather with met norway's own symbols ([#666](https://github.com/centralcmd/odyssey/issues/666)) ([35334c2](https://github.com/centralcmd/odyssey/commit/35334c24dbf8b48a7f3edd954cc4f956a22ac1d5))
* use the nearest weather point instead of linking places to points ([#669](https://github.com/centralcmd/odyssey/issues/669)) ([f0b85c2](https://github.com/centralcmd/odyssey/commit/f0b85c2054e98f56cc1774208db55c84325c9457))


### Bug Fixes

* **client:** remove the divider above the journal leaf weather ([#664](https://github.com/centralcmd/odyssey/issues/664)) ([a94c55e](https://github.com/centralcmd/odyssey/commit/a94c55ef1ef5d8350a4ccb1043c3726fe9c74194))

## [0.56.0](https://github.com/centralcmd/odyssey/compare/v0.55.0...v0.56.0) (2026-12-06)


### Features

* **client:** show season, episode and published date in the podcast player ([#655](https://github.com/centralcmd/odyssey/issues/655)) ([36cf2a0](https://github.com/centralcmd/odyssey/commit/36cf2a04e8217dd5fdf2e7c94fbb637a02d91ad1))
* **core:** delete a weather point or its history in one step ([#661](https://github.com/centralcmd/odyssey/issues/661)) ([63c5e0a](https://github.com/centralcmd/odyssey/commit/63c5e0a4593c52e281d8c66edf8c9c4cae83b6c9))
* dashboard exchange-rate history chart ([#663](https://github.com/centralcmd/odyssey/issues/663)) ([129efe1](https://github.com/centralcmd/odyssey/commit/129efe1626daec625490e15fa20c2c9020fd22b0))
* show the journal weather as a glyph and high in the date leaf ([#662](https://github.com/centralcmd/odyssey/issues/662)) ([c6abba0](https://github.com/centralcmd/odyssey/commit/c6abba058d2b73d884fbf745fbd675be7ffe0bec))
* store and show weather station locations and per-day attribution ([#660](https://github.com/centralcmd/odyssey/issues/660)) ([8268077](https://github.com/centralcmd/odyssey/commit/8268077f95435efb94b79ed19876af089cc88baa))


### Refactoring

* **client:** show podcast about and show notes as description tiles ([#658](https://github.com/centralcmd/odyssey/issues/658)) ([6c91f81](https://github.com/centralcmd/odyssey/commit/6c91f816d06c8c54f8849216c02d55e1b47c6754))

## [0.55.0](https://github.com/centralcmd/odyssey/compare/v0.54.1...v0.55.0) (2026-12-05)


### Features

* **api:** download all episodes of a podcast feed to the server ([#645](https://github.com/centralcmd/odyssey/issues/645)) ([e124998](https://github.com/centralcmd/odyssey/commit/e124998a12bfb059365e38ce65020d035e126254))
* **client:** add the shared OdsMediaPlayer from the design system ([#650](https://github.com/centralcmd/odyssey/issues/650)) ([1185fb0](https://github.com/centralcmd/odyssey/commit/1185fb05e5187ef0ee538c19385b1a4296a49a71))
* **client:** draw every podcast audio state as the media player card ([#652](https://github.com/centralcmd/odyssey/issues/652)) ([0648969](https://github.com/centralcmd/odyssey/commit/0648969bea5bca5961627083aa6c47c17cfe0e1f))
* **client:** play podcast episodes in the shared OdsMediaPlayer card ([#651](https://github.com/centralcmd/odyssey/issues/651)) ([ddfbd90](https://github.com/centralcmd/odyssey/commit/ddfbd907deea66e021753301cd8e6dcece251691))
* **core:** make the per-fetch feed item cap a setting ([#646](https://github.com/centralcmd/odyssey/issues/646)) ([b25db18](https://github.com/centralcmd/odyssey/commit/b25db18362623b34145075b44f8f4c2e0ef50214))
* custom image for news feeds ([#649](https://github.com/centralcmd/odyssey/issues/649)) ([bf4c21f](https://github.com/centralcmd/odyssey/commit/bf4c21f75a10ece61d0d176123407227f4b36344))


### Bug Fixes

* **api:** accept the text/x-opml+xml type on opml import ([#642](https://github.com/centralcmd/odyssey/issues/642)) ([69cf7a3](https://github.com/centralcmd/odyssey/commit/69cf7a3a7725df1cf8cca64a5139f301b716d4f4))
* **client:** let the weather delete button reach its confirm handler ([#654](https://github.com/centralcmd/odyssey/issues/654)) ([7bf89a8](https://github.com/centralcmd/odyssey/commit/7bf89a8b34d67c5b7d32d8c13407d1a93d88a561))
* **client:** route file drops on the upload dropzone to the file input ([#643](https://github.com/centralcmd/odyssey/issues/643)) ([a5f8c4c](https://github.com/centralcmd/odyssey/commit/a5f8c4c613f7644104f36e2eda0665d24046b427))

## [0.54.1](https://github.com/centralcmd/odyssey/compare/v0.54.0...v0.54.1) (2026-12-05)


### Bug Fixes

* **client:** send the podcast fields when pausing or resuming a feed ([#639](https://github.com/centralcmd/odyssey/issues/639)) ([972c72e](https://github.com/centralcmd/odyssey/commit/972c72ee608e7ccc4d9cd550e8d0d7feae06a5be))
* **core:** let a paused news feed finish downloading its queued images ([#638](https://github.com/centralcmd/odyssey/issues/638)) ([9f90817](https://github.com/centralcmd/odyssey/commit/9f90817f7da51b0af7eff76d4ea00dd4d990351b))
* **core:** pausing or archiving a podcast stops new downloads but finishes queued ones ([#640](https://github.com/centralcmd/odyssey/issues/640)) ([a7b5972](https://github.com/centralcmd/odyssey/commit/a7b5972fc2fe8e8603839efda398170c67689e0e))


### CI/CD

* report build-and-test as a commit status from the dispatched run ([#641](https://github.com/centralcmd/odyssey/issues/641)) ([2537544](https://github.com/centralcmd/odyssey/commit/25375441a19a928bf5c839fbced20f5410afa9af))
* run ci on the release pr and restore the required build-and-test check ([#635](https://github.com/centralcmd/odyssey/issues/635)) ([29164e8](https://github.com/centralcmd/odyssey/commit/29164e8842f25897da5ad431b1d656623fe2ad1a))
* skip the duplicate pull_request run on the release pr ([#637](https://github.com/centralcmd/odyssey/issues/637)) ([a0e5a93](https://github.com/centralcmd/odyssey/commit/a0e5a93a92cd907fe20e16d3a1d122f0b2a17fe0))

## [0.54.0](https://github.com/centralcmd/odyssey/compare/v0.53.0...v0.54.0) (2026-12-05)


### ⚠ BREAKING CHANGES

* recipe ingredient requests and reads no longer carry amountMax or preparation. Existing values are folded into the ingredient name by the migration, which only a backup restore undoes.

### Features

* add ai recipe import ([#611](https://github.com/centralcmd/odyssey/issues/611)) ([ad28c12](https://github.com/centralcmd/odyssey/commit/ad28c125dd868821d9b1aba5d4af65e052dd003d))
* add news full-article extraction ([#622](https://github.com/centralcmd/odyssey/issues/622)) ([5eff9f8](https://github.com/centralcmd/odyssey/commit/5eff9f8e2ca54ff1225537c54416a70529d7929e))
* books credited-author filter, specific isbn errors and the tag delete-blocked dialog ([#626](https://github.com/centralcmd/odyssey/issues/626)) ([8c5b861](https://github.com/centralcmd/odyssey/commit/8c5b861c9b9dbbedc3418d87793fb4f85a347829))
* **client:** count articles per feed in the news overviews ([#608](https://github.com/centralcmd/odyssey/issues/608)) ([8b09f5f](https://github.com/centralcmd/odyssey/commit/8b09f5fd3624fdf011dd69d7401380d4a6cd3868))
* **client:** create tags inline from the book, feed and article tag fields ([#607](https://github.com/centralcmd/odyssey/issues/607)) ([0b83b08](https://github.com/centralcmd/odyssey/commit/0b83b08c9a9c70302832d7f5dd9187e6f848beca))
* **client:** page the recipe imports list from the server as it scrolls ([#616](https://github.com/centralcmd/odyssey/issues/616)) ([c6b5054](https://github.com/centralcmd/odyssey/commit/c6b5054813a8d8624dc8aa3af1146141d7b9c413))
* **client:** sync news, podcasts, books and background jobs to the design system ([#625](https://github.com/centralcmd/odyssey/issues/625)) ([b134b6c](https://github.com/centralcmd/odyssey/commit/b134b6c239324673aac3c180782aa1d5415ffe52))
* detect a news feed's type and carry it through opml ([#623](https://github.com/centralcmd/odyssey/issues/623)) ([ace9d18](https://github.com/centralcmd/odyssey/commit/ace9d18006b50cb8bba95f83754d16c4ac0a4515))
* play stored podcast episodes in the browser ([#600](https://github.com/centralcmd/odyssey/issues/600)) ([baaad05](https://github.com/centralcmd/odyssey/commit/baaad05aa3a6aaf016accdfbd4edc78a0d849f3f))
* sync the client with the design system at 1795477868-c9a2 and simplify recipe ingredients ([#598](https://github.com/centralcmd/odyssey/issues/598)) ([32c8717](https://github.com/centralcmd/odyssey/commit/32c8717d1b2f6eb2ec70be13fbabcad36328e83f))
* transaction-tag delete-blocked dialog from the design-system sync ([#633](https://github.com/centralcmd/odyssey/issues/633)) ([3c5201f](https://github.com/centralcmd/odyssey/commit/3c5201f479497436bbaa4359a53d7ac81af02d57))


### Bug Fixes

* **client:** open the new feed dialog with an empty feed url ([#609](https://github.com/centralcmd/odyssey/issues/609)) ([ff9fce3](https://github.com/centralcmd/odyssey/commit/ff9fce3d1b373b20285ca0c5b39c3f800a94438d))
* **core:** let podcast audio retention start a manual run ([#617](https://github.com/centralcmd/odyssey/issues/617)) ([244bb4f](https://github.com/centralcmd/odyssey/commit/244bb4f653cc26834a41dbf4c65ac1844e055b33)), closes [#615](https://github.com/centralcmd/odyssey/issues/615)
* tell background-job health from activity and record article extraction ([#624](https://github.com/centralcmd/odyssey/issues/624)) ([30819fc](https://github.com/centralcmd/odyssey/commit/30819fc0c358ae7f580bf9126f6c4778edceda82))


### Documentation

* allow on/off switches for third-party integrations ([#601](https://github.com/centralcmd/odyssey/issues/601)) ([961956a](https://github.com/centralcmd/odyssey/commit/961956a9227fedc28107f6f938502b9b85c4b033))

## [0.53.0](https://github.com/centralcmd/odyssey/compare/v0.52.0...v0.53.0) (2026-11-23)


### ⚠ BREAKING CHANGES

* **migrations:** a database older than v0.51.0 is refused by the migrations job, which names v0.51.0 as the release to upgrade through. Upgrade to v0.51.0 and let its migrations job complete first. A data problem after this deploy is undone by restoring the pre-deploy dump.

### Features

* **migrations:** rebaseline the migration chain at v0.51.0 ([#591](https://github.com/centralcmd/odyssey/issues/591)) ([9dc644f](https://github.com/centralcmd/odyssey/commit/9dc644f8f0863b83e55ad29ead84104f7e151aff))

## [0.52.0](https://github.com/centralcmd/odyssey/compare/v0.51.0...v0.52.0) (2026-11-22)


### Features

* **migrations:** add the guarded migration rebaseline mechanism ([#588](https://github.com/centralcmd/odyssey/issues/588)) ([e169f3e](https://github.com/centralcmd/odyssey/commit/e169f3e61c1155e55e27dcf3bce93b7ffcb06cfd))

## [0.51.0](https://github.com/centralcmd/odyssey/compare/v0.50.1...v0.51.0) (2026-11-22)


### Features

* **api:** replace swashbuckle with the built-in openapi generator and scalar ([#582](https://github.com/centralcmd/odyssey/issues/582)) ([36b962c](https://github.com/centralcmd/odyssey/commit/36b962cd38a47db18d0a3ec1beef8ae580a333b4))

## [0.50.1](https://github.com/centralcmd/odyssey/compare/v0.50.0...v0.50.1) (2026-11-22)


### Bug Fixes

* **infra:** raise the client nginx request-header buffers to 32k ([#584](https://github.com/centralcmd/odyssey/issues/584)) ([f4d7702](https://github.com/centralcmd/odyssey/commit/f4d77026e382fa84da5eef3c918bf9f7899a0a69))

## [0.50.0](https://github.com/centralcmd/odyssey/compare/v0.49.0...v0.50.0) (2026-11-22)


### Features

* add recipes ([#573](https://github.com/centralcmd/odyssey/issues/573)) ([4e94156](https://github.com/centralcmd/odyssey/commit/4e94156f04eaf528a888e8e0615248c623f6ee3f))
* add the books catalogue ([#577](https://github.com/centralcmd/odyssey/issues/577)) ([8e3740a](https://github.com/centralcmd/odyssey/commit/8e3740aa62f067ca7b71157aebc6072acccf83f9))
* add the tiingo price source, the phase 1 amendments and their UI ([#471](https://github.com/centralcmd/odyssey/issues/471)) ([023fd4b](https://github.com/centralcmd/odyssey/commit/023fd4b17b070b13a87cde33f0a860a7b1082148))
* podcasts in the news reader ([#575](https://github.com/centralcmd/odyssey/issues/575)) ([cf0077f](https://github.com/centralcmd/odyssey/commit/cf0077fc25d2b9bb2165c16da8629b61e2fc6d19))


### CI/CD

* check whitespace formatting and pr titles ([#579](https://github.com/centralcmd/odyssey/issues/579)) ([8656c35](https://github.com/centralcmd/odyssey/commit/8656c35d2f2182f8cef0e5355bd03e70efc5bb95))

## [0.49.0](https://github.com/centralcmd/odyssey/compare/v0.48.0...v0.49.0) (2026-11-21)


### Features

* **migrations:** make journal and task tag names unique ([#574](https://github.com/centralcmd/odyssey/issues/574)) ([b73ae90](https://github.com/centralcmd/odyssey/commit/b73ae90758f6ed5fd9df0164f44afc76b9ca3011))
* sync the client with the design system at 1795262817-2dbb ([#570](https://github.com/centralcmd/odyssey/issues/570)) ([5ed3c0a](https://github.com/centralcmd/odyssey/commit/5ed3c0a71757dd9d707a9a4350040669a790ce6a))


### Refactoring

* apply the november 2026 maintainability review ([#555](https://github.com/centralcmd/odyssey/issues/555)) ([977f175](https://github.com/centralcmd/odyssey/commit/977f17509e72a673ae2df651aa9b19a128a5b92b))
* **client:** maintainability clean-up from the frontend review ([#542](https://github.com/centralcmd/odyssey/issues/542)) ([484999c](https://github.com/centralcmd/odyssey/commit/484999c4263c104ed9264315cf7793f1c7bc4a4b))
* **migrations:** drop the legacy file blob storage ([#550](https://github.com/centralcmd/odyssey/issues/550)) ([5b224ff](https://github.com/centralcmd/odyssey/commit/5b224ff66d173caef8910c435bce8429f8ca6a66))
* remove dead code found by the maintainability review ([#540](https://github.com/centralcmd/odyssey/issues/540)) ([cb7c211](https://github.com/centralcmd/odyssey/commit/cb7c211b33941f842dd3094ace6e3f577fd8883f))


### Documentation

* full documentation review — fixes, claude.md split and doc lint ([#572](https://github.com/centralcmd/odyssey/issues/572)) ([246fe04](https://github.com/centralcmd/odyssey/commit/246fe04f6e7fd296d046e920f28bef482a6692c6))


### CI/CD

* parse the release pr output in the perf dispatch script ([#553](https://github.com/centralcmd/odyssey/issues/553)) ([8832038](https://github.com/centralcmd/odyssey/commit/8832038245e87378c8acdc2b72c2185ab852d865))

## [0.48.0](https://github.com/centralcmd/odyssey/compare/v0.47.0...v0.48.0) (2026-11-19)


### Features

* **core:** store fetched exchange rates in the published direction only ([c5f9b19](https://github.com/centralcmd/odyssey/commit/c5f9b19ba7cce97914f73a02a960d19cf575abc8))

## [0.47.0](https://github.com/centralcmd/odyssey/compare/v0.46.0...v0.47.0) (2026-11-19)


### Features

* sync the client with the design system at 1795121522-cc6f ([91812da](https://github.com/centralcmd/odyssey/commit/91812da809fe079b7cf3fe1fe714294799642664))


### Refactoring

* put news tags on the shared tag contract and page ([88dbf6e](https://github.com/centralcmd/odyssey/commit/88dbf6e6f485dc2d94d1c7e25841f7f820f6244d))

## [0.46.0](https://github.com/centralcmd/odyssey/compare/v0.45.0...v0.46.0) (2026-11-19)


### Features

* carry files and photos on calendar events through links and ics ([2d20375](https://github.com/centralcmd/odyssey/commit/2d2037547ed9a73264644ae41fffc9dd97149016))
* carry journal files and photos inline in vjournal export and import ([#515](https://github.com/centralcmd/odyssey/issues/515)) ([9c73359](https://github.com/centralcmd/odyssey/commit/9c73359ed6b545cd414ea8cad0232cadf8a01fda))
* **client:** add icon search and 48 icons to the tag icon picker ([#512](https://github.com/centralcmd/odyssey/issues/512)) ([8ad3920](https://github.com/centralcmd/odyssey/commit/8ad3920db807a8bd8bcb90041d42b38cdbaa237f))
* **client:** move weather points into the internet module ([289a333](https://github.com/centralcmd/odyssey/commit/289a333ccd8c5b4a4a0a8de0223e2a1386f8b2d5))
* **core:** carry attached files inline in task ics export and import ([#511](https://github.com/centralcmd/odyssey/issues/511)) ([82ab548](https://github.com/centralcmd/odyssey/commit/82ab548972b383e48975d82c773f1444208ed5af))
* **core:** invert fetched exchange rates at read time ([3aa881a](https://github.com/centralcmd/odyssey/commit/3aa881a193666cb983d593ddb7d34c4835782398))
* **core:** stream calendar ics export and import ([69a4bdc](https://github.com/centralcmd/odyssey/commit/69a4bdc2ed2139a5010cc191ea9b8af88243111f))
* keep calendar series faithful across edits, zones and ics ([8298574](https://github.com/centralcmd/odyssey/commit/82985745348e7d1b73f4ead89e873e95ce20f64a))
* news reader for the internet module ([#507](https://github.com/centralcmd/odyssey/issues/507)) ([15c2b39](https://github.com/centralcmd/odyssey/commit/15c2b39992cfb51f853be02516bf78dba595d532))
* opml import and export for news feeds ([#513](https://github.com/centralcmd/odyssey/issues/513)) ([184fbb5](https://github.com/centralcmd/odyssey/commit/184fbb5af8d0096ca08aab752b2eb1625712d459))


### Bug Fixes

* **core:** carry line 2, coordinates, country names and archive state through vcard ([#510](https://github.com/centralcmd/odyssey/issues/510)) ([9ee56ba](https://github.com/centralcmd/odyssey/commit/9ee56baeb2779e86583b3d12c559fc7788154115))
* **deps:** restore green main — tooltip focus test and .net 10 line ([#499](https://github.com/centralcmd/odyssey/issues/499)) ([5ec7c37](https://github.com/centralcmd/odyssey/commit/5ec7c377ebb904676d84dc6ca67a93dfd9dcda26))


### Performance

* **core:** index the fetched-only lookup and tighten the tests ([d62a54f](https://github.com/centralcmd/odyssey/commit/d62a54f3c51e0b1d176127215eb5e60f10a4945e))


### Refactoring

* **core:** use the provider equality in the status rank too ([e7a7119](https://github.com/centralcmd/odyssey/commit/e7a711951aa7f77389a22b607e03e1c6ae730a5f))


### Documentation

* **config:** allow up to four review rounds in agent review loops ([f0a330d](https://github.com/centralcmd/odyssey/commit/f0a330dab539e0cea422c69a6ce4956fbaf6ce41))
* merged news reader specs for implementation ([#483](https://github.com/centralcmd/odyssey/issues/483)) ([d73eeda](https://github.com/centralcmd/odyssey/commit/d73eeda5ebbd0ade34cbb1bfa0731fa5173ca08c))


### CI/CD

* bump the actions group with 3 updates ([ca609ee](https://github.com/centralcmd/odyssey/commit/ca609eefa49a7386588dbf9432b531b6326b595b))
* bump the docker group across 4 directories with 2 updates ([b6945a5](https://github.com/centralcmd/odyssey/commit/b6945a5d1cb7b44cff77b08139b83f2751f5d046))

## [0.45.0](https://github.com/centralcmd/odyssey/compare/v0.44.0...v0.45.0) (2026-11-09)


### ⚠ BREAKING CHANGES

* **core:** POST /api/photos takes multipart form data; photo DTOs drop FileId; journal entries take photoIds. MovePhotoOriginalsToObjectStore's Down() works only before the backfill has moved a photo; afterwards a rollback is a backup restore.
* send aliases, descriptions and admin guidance to file analysis ([#440](https://github.com/centralcmd/odyssey/issues/440))
* **api:** remove the whole-database JSON export

### Features

* **api:** add instrument, price, purge and watchlist endpoints ([3890982](https://github.com/centralcmd/odyssey/commit/3890982b2b49aef8aa7c7bef99974a7a2c539655))
* **api:** remove the whole-database JSON export ([cf2efbe](https://github.com/centralcmd/odyssey/commit/cf2efbea4867019cf8f71c9acb8d24af2b42a86f))
* **client:** design-system sync — instruments UI, table extensions, copy drift ([#457](https://github.com/centralcmd/odyssey/issues/457)) ([b2e0882](https://github.com/centralcmd/odyssey/commit/b2e0882ecfcf6fa3df6e08aea0f98da479288d01))
* **client:** streamline the background jobs overview ([#464](https://github.com/centralcmd/odyssey/issues/464)) ([64d7d96](https://github.com/centralcmd/odyssey/commit/64d7d961e66a4ae94cb1620e05bf299f922a7fb1))
* **core:** add the multi-source instrument-price sync framework ([8312916](https://github.com/centralcmd/odyssey/commit/8312916e169aeb256a24569c5e42460893ca7bc6))
* **core:** store every file on the object store, by area ([#454](https://github.com/centralcmd/odyssey/issues/454)) ([abd4c39](https://github.com/centralcmd/odyssey/commit/abd4c395f6f1a8979a14665273dd8fd8f227d689))
* **core:** store photo originals on the object store ([#441](https://github.com/centralcmd/odyssey/issues/441)) ([c347014](https://github.com/centralcmd/odyssey/commit/c347014c8bb013ba7264cf5a8f6245b162dcf4f9))
* **data:** add instrument and instrument-price schema ([4044ecd](https://github.com/centralcmd/odyssey/commit/4044ecda0058105468d853da75e4171c4114d311))
* one tag chip for tags, albums and calendars ([#443](https://github.com/centralcmd/odyssey/issues/443)) ([00f056a](https://github.com/centralcmd/odyssey/commit/00f056a21481f5cb5554abba8a6123e623f802ef))
* run statement analysis as a background job in the worker ([#450](https://github.com/centralcmd/odyssey/issues/450)) ([e88a1f4](https://github.com/centralcmd/odyssey/commit/e88a1f4bd487e56dc9ea994284bacd47d40e6abc))
* send aliases, descriptions and admin guidance to file analysis ([#440](https://github.com/centralcmd/odyssey/issues/440)) ([c376f0a](https://github.com/centralcmd/odyssey/commit/c376f0a74041e42b1ca2cc8a8f6efa5b8de4ecff))
* weather on calendar events and journal entries ([#438](https://github.com/centralcmd/odyssey/issues/438)) ([0b46460](https://github.com/centralcmd/odyssey/commit/0b46460c2f9d648edfab6c821070600a0f3af124))
* weather point history windows ([#442](https://github.com/centralcmd/odyssey/issues/442)) ([0a18a1d](https://github.com/centralcmd/odyssey/commit/0a18a1de6156abfd9963f2bd7a5734351c8eb42a))


### Bug Fixes

* **client:** align instrument filter, add a status filter and type colours ([#465](https://github.com/centralcmd/odyssey/issues/465)) ([d755910](https://github.com/centralcmd/odyssey/commit/d755910b7e75a64183b17e5fa893032969de976d))
* **client:** tag chips take their tag's colour instead of a dot ([#432](https://github.com/centralcmd/odyssey/issues/432)) ([d1e74e6](https://github.com/centralcmd/odyssey/commit/d1e74e6fc8438cce118025c9cee888f2228fba77))
* **core:** address the first review round on instrument prices ([ddeda1f](https://github.com/centralcmd/odyssey/commit/ddeda1fe2d35bfc83b01ac054359966033df953f)), closes [#446](https://github.com/centralcmd/odyssey/issues/446)
* **core:** log price-source keys from the catalogue, not the request ([52d2e42](https://github.com/centralcmd/odyssey/commit/52d2e4240f007d0dd420e0ca103d51afd90ebe72)), closes [#446](https://github.com/centralcmd/odyssey/issues/446)


### Refactoring

* **core:** keep the instrument module off the journal namespace ([c4fe816](https://github.com/centralcmd/odyssey/commit/c4fe8165a9b11a0d32911846ffad164205beb253)), closes [#446](https://github.com/centralcmd/odyssey/issues/446)

## [0.44.0](https://github.com/centralcmd/odyssey/compare/v0.43.0...v0.44.0) (2026-11-07)


### Features

* **client:** sync the client to design-system artifact version 1794072419-6b02 ([043aa37](https://github.com/centralcmd/odyssey/commit/043aa3730988f4db231d020e2b866583d60b43af))
* open a day's hourly forecast from the weather day strip ([61d2f73](https://github.com/centralcmd/odyssey/commit/61d2f73ba8937e02ce1f640f70354cb5d3e746e5))
* unified background-job run history ([75c3a8a](https://github.com/centralcmd/odyssey/commit/75c3a8aef3a0d2a331aa26552bd7adf70abe73ab))


### CI/CD

* Bump the actions group with 2 updates ([23a163e](https://github.com/centralcmd/odyssey/commit/23a163e1be78b8de191a55fea5a287c6aefe585e))
* Bump the docker group across 4 directories with 2 updates ([5afcb65](https://github.com/centralcmd/odyssey/commit/5afcb65f3e3f81d33dc724bac527cf15b9db8282))

## [0.43.0](https://github.com/centralcmd/odyssey/compare/v0.42.0...v0.43.0) (2026-11-06)


### Features

* album icon and colour ([#412](https://github.com/centralcmd/odyssey/issues/412)) ([f967fc7](https://github.com/centralcmd/odyssey/commit/f967fc72321de99e8c907a9c1aafd473488fecfc))
* calendar colors work like tag colors ([#405](https://github.com/centralcmd/odyssey/issues/405)) ([1f0f727](https://github.com/centralcmd/odyssey/commit/1f0f7271e3787a82c015035243b3cc21fe35feb5))
* **client:** show tag icons on tag chips instead of card titles ([10ad433](https://github.com/centralcmd/odyssey/commit/10ad433f2d593d1292495f80d3c78869694e3c15))
* **client:** show the map and forecast in an open weather point ([#411](https://github.com/centralcmd/odyssey/issues/411)) ([4d01f8f](https://github.com/centralcmd/odyssey/commit/4d01f8fd31d6fff34ddb3f5ca0f6d8655152ba79))
* **client:** sync the client to design-system artifact version 1793913330-b7a8 ([#416](https://github.com/centralcmd/odyssey/issues/416)) ([01a12f3](https://github.com/centralcmd/odyssey/commit/01a12f39dff767585a8dc311410d2240d5bc871e))
* **client:** tag icons and darker tiles in journal module overviews ([379debf](https://github.com/centralcmd/odyssey/commit/379debfd9666e012f591276ca4158ac4eb53070b))
* **client:** tint overview by-tag rows in each tag's colour ([86a1ae5](https://github.com/centralcmd/odyssey/commit/86a1ae572eddab0ec53bba0eb770b8b75045a850))
* **client:** widen the tag icon catalogue and enlarge the picker ([#391](https://github.com/centralcmd/odyssey/issues/391)) ([83a5f93](https://github.com/centralcmd/odyssey/commit/83a5f9365d31801e93834315eb0e195d97321574))
* location map with one pin ([9c2868e](https://github.com/centralcmd/odyssey/commit/9c2868e51712974a4179f4f078b31510c11951a6))
* sync the client to design-system artifact ([df065c4](https://github.com/centralcmd/odyssey/commit/df065c41e82c1e45a733eb34182e6f7a6a8c6946))
* tag colors on every tag type ([fa098ef](https://github.com/centralcmd/odyssey/commit/fa098ef5144ed06e45178bf0ed2a7f81ca02ce0e))
* unified locations ([3b340c2](https://github.com/centralcmd/odyssey/commit/3b340c228c72ad0877cbd2a0e256d3c5bd0ad4ee))
* weather points shared by many locations ([3aeab0d](https://github.com/centralcmd/odyssey/commit/3aeab0ddc28ee959df795c84200890c0e4e84e71))


### Bug Fixes

* **client:** bring the journal, tasks, photos, locations and calendar filters in line ([4506dbf](https://github.com/centralcmd/odyssey/commit/4506dbf0b736ceeb63cd8a15c9dd256ee42538bf))
* **client:** give the files, users and analysis log filters their glyphs ([#408](https://github.com/centralcmd/odyssey/issues/408)) ([1acfe7c](https://github.com/centralcmd/odyssey/commit/1acfe7c62f2c67bbe96412e2a61392ee28503cd4))
* **client:** give the tag pages' Status filter its glyphs ([8ac2ae8](https://github.com/centralcmd/odyssey/commit/8ac2ae8f32a7b8d58a0e2c911c6d9cc3b34fad81))
* **client:** recess the account overview cards like the journal tiles ([#396](https://github.com/centralcmd/odyssey/issues/396)) ([a78d345](https://github.com/centralcmd/odyssey/commit/a78d345dd3d18ff19281c8386a6fc07a666197fb))
* **client:** repair the search-region date range and single sort label ([#397](https://github.com/centralcmd/odyssey/issues/397)) ([57d60ba](https://github.com/centralcmd/odyssey/commit/57d60ba05f76702d1df714c97b77ddee61eaea13))
* **client:** size and label the remaining finance filter dropdowns ([274c567](https://github.com/centralcmd/odyssey/commit/274c567e10dec7c4ef35a5cd7c8591e574296341))
* **client:** standardize the finance filter-bar dropdowns ([a6c6ec6](https://github.com/centralcmd/odyssey/commit/a6c6ec6c96dc447dd8a68d322cba7d9e8e6b30eb))
* **client:** unify search-region control borders and recess their fill ([109a78b](https://github.com/centralcmd/odyssey/commit/109a78b2c00e16688d02ac98a7b578ad1230775c))


### CI/CD

* bound the integration tier's startup and the test job ([#402](https://github.com/centralcmd/odyssey/issues/402)) ([1cb54ea](https://github.com/centralcmd/odyssey/commit/1cb54eaeb9466bd0f034edd18f2e9288cb5a84e0))

## [0.42.0](https://github.com/centralcmd/odyssey/compare/v0.41.0...v0.42.0) (2026-11-01)


### Features

* file system object storage and photo thumbnails ([3327465](https://github.com/centralcmd/odyssey/commit/33274657630e3156e8432dd74ab29ab27a1c2c46))


### CI/CD

* Bump the actions group with 2 updates ([d51c6fa](https://github.com/centralcmd/odyssey/commit/d51c6fa3ce04cdd797eed89a7880259198965a9f))

## [0.41.0](https://github.com/centralcmd/odyssey/compare/v0.40.0...v0.41.0) (2026-10-29)


### Features

* household locations with a geocoding search proxy ([#352](https://github.com/centralcmd/odyssey/issues/352)) ([7bb6ed8](https://github.com/centralcmd/odyssey/commit/7bb6ed80edf8590d8f48e3084e6ab25c6d99f604))
* sync exchange rates from norges bank ([#354](https://github.com/centralcmd/odyssey/issues/354)) ([d1e1d77](https://github.com/centralcmd/odyssey/commit/d1e1d771f1d789786db52f8e1f6231f316e38252))
* weather from MET Norway for household locations ([#355](https://github.com/centralcmd/odyssey/issues/355)) ([14492a8](https://github.com/centralcmd/odyssey/commit/14492a8b64b03c0042fc6c9b2a1952cb294a8c41))


### Bug Fixes

* **aspire:** start the stack on fedora and speed up the integration tier ([#364](https://github.com/centralcmd/odyssey/issues/364)) ([2d83cda](https://github.com/centralcmd/odyssey/commit/2d83cdaae94e167c5afcbc2df1ba202ef8f091e5))


### CI/CD

* Bump anthropics/claude-code-action ([#369](https://github.com/centralcmd/odyssey/issues/369)) ([6de5775](https://github.com/centralcmd/odyssey/commit/6de5775bec565e8a1b46686e97d1d8025169db35))

## [0.40.0](https://github.com/centralcmd/odyssey/compare/v0.39.0...v0.40.0) (2026-10-22)


### Features

* **client:** add by-status totals to accounts, tax and budgets overviews ([#338](https://github.com/centralcmd/odyssey/issues/338)) ([09508dc](https://github.com/centralcmd/odyssey/commit/09508dc7a17d0b81b42e2e28d405ad81b5ad5446))
* **client:** rename contract and property documents from the edit dialog ([#333](https://github.com/centralcmd/odyssey/issues/333)) ([5390c07](https://github.com/centralcmd/odyssey/commit/5390c07057e7af091b9281c0a07d75c7001f4aea))
* convert a contact between person and organization ([#337](https://github.com/centralcmd/odyssey/issues/337)) ([83ab156](https://github.com/centralcmd/odyssey/commit/83ab156b1024d77233912c58a639f056dfaaef28))
* flag missing exchange rates on contracts and properties ([#342](https://github.com/centralcmd/odyssey/issues/342)) ([905c1cd](https://github.com/centralcmd/odyssey/commit/905c1cdecef01ecc76dc5b3e3e95dc7c1d042d85))
* icons for journal, task and photo tags ([#347](https://github.com/centralcmd/odyssey/issues/347)) ([8f4eb6d](https://github.com/centralcmd/odyssey/commit/8f4eb6dd66783e317fc024087e40c9f777fbe6af))


### Bug Fixes

* **client:** align every control in the page-header filter bar ([#344](https://github.com/centralcmd/odyssey/issues/344)) ([86ca53a](https://github.com/centralcmd/odyssey/commit/86ca53a98fdd1941171bf376e46b77e24a7da273))
* **client:** align term, smart-tag and settings icons with the design system ([#343](https://github.com/centralcmd/odyssey/issues/343)) ([0282fce](https://github.com/centralcmd/odyssey/commit/0282fce53a99a28547c868b6709ee206f94a5b17))
* **client:** align the term dialog's interval and every fields ([95bfcd1](https://github.com/centralcmd/odyssey/commit/95bfcd1e28f3730aced3f11ea3e12ed3c8c592b9))
* **client:** name tags created in the photo edit dialog on save ([#339](https://github.com/centralcmd/odyssey/issues/339)) ([b785160](https://github.com/centralcmd/odyssey/commit/b78516064807697a4a5dbdde5561ddf6a11838f5))
* **client:** render an empty transaction documents line without a frame ([#336](https://github.com/centralcmd/odyssey/issues/336)) ([fe27930](https://github.com/centralcmd/odyssey/commit/fe279307c106dda3ee2c9aa7ab025131591352a8))
* **client:** resolve inline-created journal tags in dialog and list ([#334](https://github.com/centralcmd/odyssey/issues/334)) ([f959a70](https://github.com/centralcmd/odyssey/commit/f959a70304af23e0805253d49a64425e7a9345f9))
* **client:** sync field help and error wiring to the design system ([7868ed1](https://github.com/centralcmd/odyssey/commit/7868ed153e7a0a37031b743187352606c33f4a1b))

## [0.39.0](https://github.com/centralcmd/odyssey/compare/v0.38.1...v0.39.0) (2026-10-20)


### Features

* **core:** add the draft contract file type ([#312](https://github.com/centralcmd/odyssey/issues/312)) ([7f9a7b8](https://github.com/centralcmd/odyssey/commit/7f9a7b802f8004aa707d656800d3a4639c3267ce))
* independent smart-tag scope for contracts ([#313](https://github.com/centralcmd/odyssey/issues/313)) ([2273fbc](https://github.com/centralcmd/odyssey/commit/2273fbccd2552d4ec29f68b7efe9ad30e2b71c2b))


### Bug Fixes

* **deps:** pin system.security.cryptography.pkcs to 10.0.13 ([e51daa8](https://github.com/centralcmd/odyssey/commit/e51daa8ce2f007086b1efdf8b509f4c98c6aaf64))


### Documentation

* update design system ([f7a4b28](https://github.com/centralcmd/odyssey/commit/f7a4b28085caa06cf1d192707b2edf96f4d57ad2))

## [0.38.1](https://github.com/centralcmd/odyssey/compare/v0.38.0...v0.38.1) (2026-10-02)


### Bug Fixes

* **api:** one rule set for the five file-attachment surfaces ([#287](https://github.com/centralcmd/odyssey/issues/287) H3, H4) ([#293](https://github.com/centralcmd/odyssey/issues/293)) ([de37904](https://github.com/centralcmd/odyssey/commit/de3790416e381e8f183a7b1f83cb4a1615045e4e))
* **api:** shared settings resolver and dead-code removal ([#287](https://github.com/centralcmd/odyssey/issues/287) steps 1–2) ([#290](https://github.com/centralcmd/odyssey/issues/290)) ([b482aeb](https://github.com/centralcmd/odyssey/commit/b482aebb31cab6ec921d053a149a9a8090ffb682))


### Refactoring

* backend low-severity cleanups from [#287](https://github.com/centralcmd/odyssey/issues/287) (L3–L9) ([#294](https://github.com/centralcmd/odyssey/issues/294)) ([28afec0](https://github.com/centralcmd/odyssey/commit/28afec008e36a8df7ebd1919f66a40ecc628bfc8))
* backend review medium findings (claims, exceptions, dtos, enum mirror, contacts, ics, core services) ([#295](https://github.com/centralcmd/odyssey/issues/295)) ([990e21b](https://github.com/centralcmd/odyssey/commit/990e21bceebcf9af0e8763d68e81ca957b6aedbf))
* split contract service and controllers, unify acting-user plumbing ([#296](https://github.com/centralcmd/odyssey/issues/296)) ([46b1753](https://github.com/centralcmd/odyssey/commit/46b17533f95342bf4305ac211a6ae25b3ca452f8))

## [0.38.0](https://github.com/centralcmd/odyssey/compare/v0.37.1...v0.38.0) (2026-10-01)


### Features

* transaction tag icons ([#285](https://github.com/centralcmd/odyssey/issues/285)) ([324f95a](https://github.com/centralcmd/odyssey/commit/324f95abc71182a7086445bc9b10a20c4357d946))


### Bug Fixes

* **api:** follow both proxy hops when resolving the client ip ([#282](https://github.com/centralcmd/odyssey/issues/282)) ([ff4d5c2](https://github.com/centralcmd/odyssey/commit/ff4d5c2562ec6e59445665e9a2460a046cbdbf6c))
* **auth:** close post /manage/info and require re-auth to change email ([#286](https://github.com/centralcmd/odyssey/issues/286)) ([83a4085](https://github.com/centralcmd/odyssey/commit/83a4085991d9305cb2728f8a1b02f29a830ad74a))
* **client:** make the chevron the users row disclosure and size chart axes in px ([#277](https://github.com/centralcmd/odyssey/issues/277)) ([9b22085](https://github.com/centralcmd/odyssey/commit/9b22085169d9232bc63e5d96e95f2b11a6934d05))
* cookie-only auth, redacted mail logs, and an unavailable-session retry panel ([#281](https://github.com/centralcmd/odyssey/issues/281)) ([8a6d074](https://github.com/centralcmd/odyssey/commit/8a6d074cb6d1481904f71414d448bb01c006d58b))
* **core:** validate file-analysis imports like any transaction write ([#284](https://github.com/centralcmd/odyssey/issues/284)) ([dc4be9d](https://github.com/centralcmd/odyssey/commit/dc4be9d92bf76768b39f8770692492ffed3ca79d))
* recurrence day-mask validation, client auth-state caching and 401 handling ([#275](https://github.com/centralcmd/odyssey/issues/275)) ([77dda9e](https://github.com/centralcmd/odyssey/commit/77dda9e29699951a73783624c9adb6f3276d1c9c))
* retry panel during an outage, phone-width overflow and nginx header/timeout ([#288](https://github.com/centralcmd/odyssey/issues/288)) ([dc0f2c3](https://github.com/centralcmd/odyssey/commit/dc0f2c326145585797901068b37f2df6b0f88a61))


### Documentation

* update design system ([894b108](https://github.com/centralcmd/odyssey/commit/894b1088edf07ca9696c0b8ecb440a9787ee89b8))
* update design system ([eff7ac1](https://github.com/centralcmd/odyssey/commit/eff7ac12ec474e6b49e630772ce96acee602372b))


### CI/CD

* require the docker and e2e test tiers in the jobs meant to run them ([574e9e6](https://github.com/centralcmd/odyssey/commit/574e9e644729f5675ae590057f939664ba519d58)), closes [#257](https://github.com/centralcmd/odyssey/issues/257)

## [0.37.1](https://github.com/centralcmd/odyssey/compare/v0.37.0...v0.37.1) (2026-09-30)


### Bug Fixes

* **api:** bound money and exchange-rate dtos to column precision ([aec432c](https://github.com/centralcmd/odyssey/commit/aec432cdee3e706857193eaf7e950fb4cb84d3cf)), closes [#240](https://github.com/centralcmd/odyssey/issues/240)
* **api:** require files.read on account, transaction and tax attach ([#236](https://github.com/centralcmd/odyssey/issues/236)) ([bd61daa](https://github.com/centralcmd/odyssey/commit/bd61daa585bb1d720e9343c2bdbde7a399f55719)), closes [#233](https://github.com/centralcmd/odyssey/issues/233)
* **api:** return 404 from put on unknown id instead of bypassing create ([#263](https://github.com/centralcmd/odyssey/issues/263)) ([628165d](https://github.com/centralcmd/odyssey/commit/628165db3cd828e17248660c0b140b6f83cc87b4)), closes [#239](https://github.com/centralcmd/odyssey/issues/239)
* **api:** sanitize renamed file names and encode content-disposition ([#270](https://github.com/centralcmd/odyssey/issues/270)) ([b65ac39](https://github.com/centralcmd/odyssey/commit/b65ac399da974d281e093b90435cb6e74734c223)), closes [#247](https://github.com/centralcmd/odyssey/issues/247)
* **client:** clear light-theme contrast on primary fills and controls ([#259](https://github.com/centralcmd/odyssey/issues/259)) ([6da3fa4](https://github.com/centralcmd/odyssey/commit/6da3fa48f02c8a959f3ef7458d7bcf6f66c4085a))
* **client:** give every page a focusable h1, autocomplete and a title ([#261](https://github.com/centralcmd/odyssey/issues/261)) ([46f9d7a](https://github.com/centralcmd/odyssey/commit/46f9d7a030874a27ecb7c9c817f53d6780b9b980))
* **client:** give menu and select triggers one real button each ([#265](https://github.com/centralcmd/odyssey/issues/265)) ([ec83ad9](https://github.com/centralcmd/odyssey/commit/ec83ad9335779897aeec4ae92a2210796b6f4e20))
* **client:** ignore superseded list responses on every list page ([#262](https://github.com/centralcmd/odyssey/issues/262)) ([0e6a54c](https://github.com/centralcmd/odyssey/commit/0e6a54c5af629958c7d4c759abd0a282837f3806))
* **client:** invalidate the tag cache after an inline tag create ([#269](https://github.com/centralcmd/odyssey/issues/269)) ([34182b9](https://github.com/centralcmd/odyssey/commit/34182b98b5ae9114284ff4021d4831dd07a4e902)), closes [#251](https://github.com/centralcmd/odyssey/issues/251)
* **client:** keep the file editor open when its save fails ([#260](https://github.com/centralcmd/odyssey/issues/260)) ([ba04dde](https://github.com/centralcmd/odyssey/commit/ba04dde8676258051c060bbd165c491558b63a23))
* **client:** stamp data-theme on the root element in dark mode ([#235](https://github.com/centralcmd/odyssey/issues/235)) ([3641792](https://github.com/centralcmd/odyssey/commit/3641792a4af5222f66872b11fcaca6b87d86c4a3))
* **core:** include the whole end day in budget and tax periods ([#268](https://github.com/centralcmd/odyssey/issues/268)) ([685c7cc](https://github.com/centralcmd/odyssey/commit/685c7cc998be55768486e8b5297f8c000672031c))
* **core:** keep stored dates on update and normalize client dates to utc ([#266](https://github.com/centralcmd/odyssey/issues/266)) ([6564a76](https://github.com/centralcmd/odyssey/commit/6564a7666183f7d8e8ca476cedaccd76e7ea28c1))
* **core:** refuse deleting a currency that is still in use ([#267](https://github.com/centralcmd/odyssey/issues/267)) ([581d9c0](https://github.com/centralcmd/odyssey/commit/581d9c0ee250b887aad2c668717a74801cd85817))


### Documentation

* update design system ([6512fa5](https://github.com/centralcmd/odyssey/commit/6512fa51c1b460d72a52db4a4e111a5788c228e2))

## [0.37.0](https://github.com/centralcmd/odyssey/compare/v0.36.0...v0.37.0) (2026-09-29)


### Features

* **client:** sync attach flows to design update a25fdc4 ([#232](https://github.com/centralcmd/odyssey/issues/232)) ([e160f56](https://github.com/centralcmd/odyssey/commit/e160f563073cb8cc627db4d213da9eacdcce0145))
* **client:** sync the frontend to the design-system cleanup update ([#225](https://github.com/centralcmd/odyssey/issues/225)) ([3921fa5](https://github.com/centralcmd/odyssey/commit/3921fa5a72a0dc45c3cb9bf5cd2b3b4ea0ed2259))
* **client:** sync the frontend to the tokens and file-type-picker design update ([#227](https://github.com/centralcmd/odyssey/issues/227)) ([a2a47a6](https://github.com/centralcmd/odyssey/commit/a2a47a64022d835b5b3974474c9c99fa0bba3523))
* scope contract smart-tag transactions to the term and parties ([#229](https://github.com/centralcmd/odyssey/issues/229)) ([c39fdd6](https://github.com/centralcmd/odyssey/commit/c39fdd6caec1068b9ce183c7c9fefd90c3bd1e58))
* sync contracts to design update dbf78ec and add the account party role ([#231](https://github.com/centralcmd/odyssey/issues/231)) ([61f3209](https://github.com/centralcmd/odyssey/commit/61f3209d2e1f69725444419e44fe705b4ee2888a))
* sync the frontend to the allocation-donuts design update ([#224](https://github.com/centralcmd/odyssey/issues/224)) ([7496d7c](https://github.com/centralcmd/odyssey/commit/7496d7c061ecb37f57abe24a6bf05e6dd35a0427))
* sync to design update 580d50e (tax settlement role, budget icons) ([#234](https://github.com/centralcmd/odyssey/issues/234)) ([75916c2](https://github.com/centralcmd/odyssey/commit/75916c2a8ab7030efe6d8c70f087520fc2c007ba))


### Bug Fixes

* **client:** align the event surfaces with the design system ([#230](https://github.com/centralcmd/odyssey/issues/230)) ([3d34ace](https://github.com/centralcmd/odyssey/commit/3d34aced019af06c77c704bca73401f99478812d))


### Documentation

* update design system ([580d50e](https://github.com/centralcmd/odyssey/commit/580d50ea4a33d15bd4cc7a24469d372ba8e794f0))
* update design system ([a25fdc4](https://github.com/centralcmd/odyssey/commit/a25fdc454e0b4c99e939bb4982481835da6bf7a5))
* update design system ([dbf78ec](https://github.com/centralcmd/odyssey/commit/dbf78ecafd763b8b69ecec64a8376f63015f41a2))
* update design system ([322f90d](https://github.com/centralcmd/odyssey/commit/322f90d8711515aada0b44cf40156de6aa523fa5))
* update design system ([43bba46](https://github.com/centralcmd/odyssey/commit/43bba467eb5250faa2bb0f2e2b0f921e4f573e65))
* update design system ([e5c5e87](https://github.com/centralcmd/odyssey/commit/e5c5e877d89ab8de69ccf06e5647eafb5f02b2f9))
* update design system ([1f75bbc](https://github.com/centralcmd/odyssey/commit/1f75bbc21fe90490cac52ef84cce495f49a189fe))

## [0.36.0](https://github.com/centralcmd/odyssey/compare/v0.35.0...v0.36.0) (2026-09-27)


### ⚠ BREAKING CHANGES

* AccountType members Property (6) and Vehicle (7) are removed; POST/PUT /api/accounts with either is a 400. AccountTotals no longer carries AssetTypedAccountCount. The data migration is not reversible: Down() drops the constraint only.

### Features

* **client:** properties page with estimates and smart tags ([cf4bc45](https://github.com/centralcmd/odyssey/commit/cf4bc45aba15f5aa837bae254d5c0b2ce718a31d))
* **client:** sync contracts and budgets to the design update ([#201](https://github.com/centralcmd/odyssey/issues/201)) ([72f76a7](https://github.com/centralcmd/odyssey/commit/72f76a7b8f019731294cc1b9dc540553aaedd0df))
* **core:** properties with estimates and smart tags ([a40db53](https://github.com/centralcmd/odyssey/commit/a40db5398023cf03092758337adf5606e6304c45)), closes [#167](https://github.com/centralcmd/odyssey/issues/167)
* properties in net worth (backend + frontend) ([#219](https://github.com/centralcmd/odyssey/issues/219)) ([3d64087](https://github.com/centralcmd/odyssey/commit/3d640874f244250f737bd124554f1e445fea01bc))
* property as a contract party ([#211](https://github.com/centralcmd/odyssey/issues/211)) ([d8d3eb2](https://github.com/centralcmd/odyssey/commit/d8d3eb26b289347a411ef493dece62919d5bb008))
* property documents (backend + frontend) ([#212](https://github.com/centralcmd/odyssey/issues/212)) ([4c52b0b](https://github.com/centralcmd/odyssey/commit/4c52b0b10a388f53a95827b1a20e0625df3aef58))
* property events (backend + frontend) ([#213](https://github.com/centralcmd/odyssey/issues/213)) ([e82e36d](https://github.com/centralcmd/odyssey/commit/e82e36d4d8f74c1478ef5c3316436e620ecdda5f))
* property homeowner association (backend + frontend) ([#220](https://github.com/centralcmd/odyssey/issues/220)) ([85b7483](https://github.com/centralcmd/odyssey/commit/85b74832c6d6e3b9f4166f01bb665fb58702794f))
* retire the property and vehicle account types ([#221](https://github.com/centralcmd/odyssey/issues/221)) ([8b07878](https://github.com/centralcmd/odyssey/commit/8b0787805b9afa03f961b8f513b832425c060e72))


### Bug Fixes

* **client:** announce the account contracts loading state ([ed3fc70](https://github.com/centralcmd/odyssey/commit/ed3fc702798bf6cda6ed0bb8c94d82e5052703a4))
* **client:** restore the TermChanged key in the design system export ([c42bc47](https://github.com/centralcmd/odyssey/commit/c42bc47dececa1c229bc3c0ae5ee155f184d1cc3))
* **data:** seed exchange-rate history across the net-worth window ([#197](https://github.com/centralcmd/odyssey/issues/197)) ([5d42b14](https://github.com/centralcmd/odyssey/commit/5d42b1426d3109b5fc6f2efbba1aaa605af144cc)), closes [#179](https://github.com/centralcmd/odyssey/issues/179)
* **infra:** skip integration tier when docker is unreachable ([e95cf9c](https://github.com/centralcmd/odyssey/commit/e95cf9c66816f68d5407cc5d95eee12b1c71b81c)), closes [#177](https://github.com/centralcmd/odyssey/issues/177)


### Documentation

* require verifying a cited precedent in the live tree ([81295a0](https://github.com/centralcmd/odyssey/commit/81295a0eefb0f90e3b536ea18e1e61cc3567a4de))
* retire the no-deployed-data premise ([#222](https://github.com/centralcmd/odyssey/issues/222)) ([260d5bc](https://github.com/centralcmd/odyssey/commit/260d5bc59e4dc1094596e58c8a8bc3db86545051))
* update design system ([069e071](https://github.com/centralcmd/odyssey/commit/069e07193aee5250159b67941633abe5cd075266))
* update design system ([bba84af](https://github.com/centralcmd/odyssey/commit/bba84aff59c66a5782d7fcf99ff6e77fb7cd3c32))
* update design system ([12535dd](https://github.com/centralcmd/odyssey/commit/12535ddaa6be71183f8a939a13fe5bc5d3f08fde))
* update design system ([81084c7](https://github.com/centralcmd/odyssey/commit/81084c7b95b54529a6626920362645181efd087e))
* update design system ([1381fb5](https://github.com/centralcmd/odyssey/commit/1381fb5ec807080c935521f745d0abc410ba93c3))
* update design system ([9ee3a95](https://github.com/centralcmd/odyssey/commit/9ee3a954709fb5bb76a89a9753a305d1d02c2c33))


### CI/CD

* Bump anthropics/claude-code-action in the actions group ([c2b35cb](https://github.com/centralcmd/odyssey/commit/c2b35cb3ac4a7b3cd2345a7fd0c69785005554cb))
* Bump nginxinc/nginx-unprivileged ([2c34c84](https://github.com/centralcmd/odyssey/commit/2c34c846e75b9131a61cdff907a4f3f87a0fca99))

## [0.35.0](https://github.com/centralcmd/odyssey/compare/v0.34.0...v0.35.0) (2026-09-24)


### ⚠ BREAKING CHANGES

* **core:** `value` on the term wire shapes is now nullable and `valueUnit` has two new members (Text = 2, DateTime = 3).
* **core:** /api/accounts/{accountId}/terms* return 404; ExistingAccount loses termCount/currentTerms, ExistingTerm loses accountId and TermExport loses accountId; Guest can no longer read these terms.

### Features

* **core:** move account terms onto contracts ([#191](https://github.com/centralcmd/odyssey/issues/191)) ([318a11c](https://github.com/centralcmd/odyssey/commit/318a11c6e0d8e82e346d040568466685dec8e975))
* **core:** text and date-time contract terms ([#194](https://github.com/centralcmd/odyssey/issues/194)) ([441cc0f](https://github.com/centralcmd/odyssey/commit/441cc0f489dc80cfe32bee59f884d57e33e28208))


### Documentation

* update design system ([6622017](https://github.com/centralcmd/odyssey/commit/6622017e6d57526dc7001321f3ea8eb483213dde))
* update design system ([a678e81](https://github.com/centralcmd/odyssey/commit/a678e81c02500af1b9fb530a412b4b7402e14ad6))

## [0.34.0](https://github.com/centralcmd/odyssey/compare/v0.33.0...v0.34.0) (2026-09-24)


### ⚠ BREAKING CHANGES

* **core:** POST/PUT of a term with TermKind other than Fee is a 400, and ExistingAccount no longer carries CurrentInterestRate or CurrentInterestRateKind.
* /api/insurance-policies is removed, along with the insurance.create/read/update/delete claims and the InsuranceExpiringSoonWindowDays, InsuranceMaxSummaryPolicies, InsuranceMaxRenewalsPerPolicy, InsuranceMaxFilesPerParent and InsuranceMaxLinksPerPolicy settings. DELETE /api/contacts/{id} renames its detach flag to detachBlockingLinks and no longer reports an insuranceLinks extension. The data export no longer emits the seven insurance tables.
* /api/subscriptions is removed, along with the subscriptions.create/read/update/delete claims and the SubscriptionRenewalWindowDays, SubscriptionMaxSummaryRenewals and SubscriptionMaxSummarySubscriptions settings. The data export no longer emits a Subscriptions table.

### Features

* **client:** sync account contracts and party view to the design system ([#186](https://github.com/centralcmd/odyssey/issues/186)) ([50eb76c](https://github.com/centralcmd/odyssey/commit/50eb76c2fdc5107ea4500c78a2b060c6e326c55d))
* **client:** sync term surfaces to the kindless design system ([#185](https://github.com/centralcmd/odyssey/issues/185)) ([4f1074f](https://github.com/centralcmd/odyssey/commit/4f1074fbadb2c05e69b280149bed6b6ba2daacfb))
* contract reference number (backend + frontend) ([#183](https://github.com/centralcmd/odyssey/issues/183)) ([3622b9e](https://github.com/centralcmd/odyssey/commit/3622b9ef745b23e9b5f7713d8cbbc00250a3e20a))
* **core:** add deposit contract type with depositor and custodian roles ([#188](https://github.com/centralcmd/odyssey/issues/188)) ([adcb971](https://github.com/centralcmd/odyssey/commit/adcb97161823a558b5b9ea3982f60c7f653c4d9f))
* **core:** fold rate term kinds into fees and remove TermKind ([#184](https://github.com/centralcmd/odyssey/issues/184)) ([439691c](https://github.com/centralcmd/odyssey/commit/439691c4e4d5478b32680763030450832eb3b559))
* remove the standalone insurance policy feature ([#180](https://github.com/centralcmd/odyssey/issues/180)) ([d1a0aa5](https://github.com/centralcmd/odyssey/commit/d1a0aa5fd9a93be09185f0eb6c252441078ceb9f))
* remove the standalone subscriptions feature ([#176](https://github.com/centralcmd/odyssey/issues/176)) ([27f62de](https://github.com/centralcmd/odyssey/commit/27f62dedc58383ee2755c973c9601f3f10b3df24))
* sync contract terms chart, name picker and rate direction to the design system ([#182](https://github.com/centralcmd/odyssey/issues/182)) ([afb91fb](https://github.com/centralcmd/odyssey/commit/afb91fb73687a765c1af3c48376f48ffdc0bb799))


### Documentation

* update design system ([fabd3d2](https://github.com/centralcmd/odyssey/commit/fabd3d28f7fa61e41da151becbe2f0944a852752))
* update design system ([aa6ab17](https://github.com/centralcmd/odyssey/commit/aa6ab17e5643d1af3d5cbc2c78c7e4d0d4d50dca))
* update design system ([aeeb3ce](https://github.com/centralcmd/odyssey/commit/aeeb3ce214f321e4da7d1fecade209e85790f93b))
* update design system ([bb6b2fc](https://github.com/centralcmd/odyssey/commit/bb6b2fcd2a64daec6f4069e9aad23409ffeb900a))
* update design system ([0468094](https://github.com/centralcmd/odyssey/commit/04680941f11c6ad395d8cb030be493e494c965ee))
* update design system ([3105a09](https://github.com/centralcmd/odyssey/commit/3105a09d70e9a3a01c38cd753c69e6d4382eb7ba))
* update design system ([654badd](https://github.com/centralcmd/odyssey/commit/654badd14579fcec80b2b4f4f09efa7845dee285))
* update design system ([3677683](https://github.com/centralcmd/odyssey/commit/3677683bc85231c5847332a67efd67b669d15ae4))

## [0.33.0](https://github.com/centralcmd/odyssey/compare/v0.32.1...v0.33.0) (2026-09-21)


### Features

* **client:** withhold the signature dates from the new-contract dialog ([430e49e](https://github.com/centralcmd/odyssey/commit/430e49e796f891af1fa08edcb15fc10695895279))
* contract event automation (backend + frontend) ([#163](https://github.com/centralcmd/odyssey/issues/163)) ([9c42c7f](https://github.com/centralcmd/odyssey/commit/9c42c7f77bedebe4d445a63eceb171e93a648c3e))
* contract object parties and a universal Guarantor (backend + frontend) ([#174](https://github.com/centralcmd/odyssey/issues/174)) ([cf07baa](https://github.com/centralcmd/odyssey/commit/cf07baaf5789eb9a1f62d9b1fbaa3d4093d4cf8c))
* contract smart tags (backend + frontend) ([#173](https://github.com/centralcmd/odyssey/issues/173)) ([2a49283](https://github.com/centralcmd/odyssey/commit/2a49283e21be65176e9de368b288626cc7f6ec38))
* contract term money direction (backend + frontend) ([#162](https://github.com/centralcmd/odyssey/issues/162)) ([a1293ae](https://github.com/centralcmd/odyssey/commit/a1293ae2cc70ab405b3fade1fd8dc938855fdbc2))
* **core:** contract party role matrix and the Loan contract type ([#160](https://github.com/centralcmd/odyssey/issues/160)) ([b434561](https://github.com/centralcmd/odyssey/commit/b4345616a0d533c704a69f966d00ba2231d45892))
* sync the frontend to the updated design system ([#156](https://github.com/centralcmd/odyssey/issues/156)) ([eac7e98](https://github.com/centralcmd/odyssey/commit/eac7e983dfec5ba5299c4da1b803d6ceb0c70eee))
* sync the smaller design-system changes since [#156](https://github.com/centralcmd/odyssey/issues/156) ([#170](https://github.com/centralcmd/odyssey/issues/170)) ([955d048](https://github.com/centralcmd/odyssey/commit/955d048129039700595144f086145159eb3e556a))


### Bug Fixes

* **client:** caption a contract party with its type alone ([ac7f495](https://github.com/centralcmd/odyssey/commit/ac7f4959123ae2f29b5f60cb20110f663e1ad309))
* **core:** refuse deleting a transaction tag that is still in use ([#171](https://github.com/centralcmd/odyssey/issues/171)) ([b7b18b7](https://github.com/centralcmd/odyssey/commit/b7b18b73c72e0091ab7b4b1f72541987d1dd8907))
* **shared:** bound the account smart-tag cap by the tagIds filter limit ([#172](https://github.com/centralcmd/odyssey/issues/172)) ([1c5d0ae](https://github.com/centralcmd/odyssey/commit/1c5d0ae37d3c6203b47543da66171a3f62168092))


### Documentation

* update design system ([2b461ae](https://github.com/centralcmd/odyssey/commit/2b461ae500d491200cc50400509172894b4516b6))
* update design system ([9ebc418](https://github.com/centralcmd/odyssey/commit/9ebc4188a98504e49548b70403a4ac4cea4b15de))
* update design system ([37b3e0e](https://github.com/centralcmd/odyssey/commit/37b3e0e0f49843196d97383813070b2fecd8daa3))
* update design system ([0700936](https://github.com/centralcmd/odyssey/commit/070093662ac08a4258e2b9acf21def1006dffdf8))
* update design system ([230e9f5](https://github.com/centralcmd/odyssey/commit/230e9f5229206feecca0478b87ef3493dc4c3edb))
* update design system ([b9528d1](https://github.com/centralcmd/odyssey/commit/b9528d1ef4fbedd6ae18b06c2acb352b7bfa5be0))
* update design system ([3586d93](https://github.com/centralcmd/odyssey/commit/3586d936a2f73778ba604dc3cf176d7ab63fb4e3))

## [0.32.1](https://github.com/centralcmd/odyssey/compare/v0.32.0...v0.32.1) (2026-09-20)


### Bug Fixes

* **client:** drop the table chrome from the empty contract documents section ([#150](https://github.com/centralcmd/odyssey/issues/150)) ([51c284b](https://github.com/centralcmd/odyssey/commit/51c284b223827829b47df9c6b462f225fbb41546))

## [0.32.0](https://github.com/centralcmd/odyssey/compare/v0.31.0...v0.32.0) (2026-09-20)


### ⚠ BREAKING CHANGES

* rename AccountTerm to Term and rework the cadence into interval + count ([#123](https://github.com/centralcmd/odyssey/issues/123))

### Features

* contract document validity fields ([#149](https://github.com/centralcmd/odyssey/issues/149)) ([14849da](https://github.com/centralcmd/odyssey/commit/14849daeb0bdca469f97ede561dae7dd17943091))
* contract events ([#143](https://github.com/centralcmd/odyssey/issues/143)) ([76fe765](https://github.com/centralcmd/odyssey/commit/76fe76505acc2ea87f55a69b3ebb549d04886396))
* contract party roles and terms ([#134](https://github.com/centralcmd/odyssey/issues/134)) ([a7ca7ea](https://github.com/centralcmd/odyssey/commit/a7ca7eabd0bab7d849233b9b5b7483fa76bf488d))
* contract signature lifecycle (Ready / Signed) ([#147](https://github.com/centralcmd/odyssey/issues/147)) ([1b8f023](https://github.com/centralcmd/odyssey/commit/1b8f023f0913e4dd0fdd7d300fab1824ecef1d3c))
* contract terms — what an agreement costs, as a dated history ([#137](https://github.com/centralcmd/odyssey/issues/137)) ([0f6a010](https://github.com/centralcmd/odyssey/commit/0f6a010560e6ab12b207bdefcaf99535385e0207))
* contracts run rate, next charges and four more contract types ([#139](https://github.com/centralcmd/odyssey/issues/139)) ([9da4b6d](https://github.com/centralcmd/odyssey/commit/9da4b6d6dc731c180fe51f8963d4cc56558d12f5))
* pause a contract ([#142](https://github.com/centralcmd/odyssey/issues/142)) ([70e189e](https://github.com/centralcmd/odyssey/commit/70e189e2453530671ccca956d99f47a19eb14846))
* rename AccountTerm to Term and rework the cadence into interval + count ([#123](https://github.com/centralcmd/odyssey/issues/123)) ([330dffa](https://github.com/centralcmd/odyssey/commit/330dffadce0bfae16760899257c91e4887a33d2c))


### Bug Fixes

* **client:** follow MudBlazor 9.10.0's menu roles in OdsTypeSelect and OdsMenu ([#133](https://github.com/centralcmd/odyssey/issues/133)) ([78b23e0](https://github.com/centralcmd/odyssey/commit/78b23e017ce24d261705c0d14e9019ef038d0ae7))
* **client:** sync the contracts surface to the design system ([#148](https://github.com/centralcmd/odyssey/issues/148)) ([fa1440a](https://github.com/centralcmd/odyssey/commit/fa1440a71eba54328acfac815cee6f14192b2e22))


### Documentation

* **client:** order the design-system sync and require a completeness pass ([a558aec](https://github.com/centralcmd/odyssey/commit/a558aec77a8b6e6ed81323354b7b13acf5ab0267))
* deduplicate the Claude skills onto shared rules files ([#116](https://github.com/centralcmd/odyssey/issues/116)) ([da718ec](https://github.com/centralcmd/odyssey/commit/da718ec27a8161fb7cb75ada5c03fc08147adbfa))
* **infra:** split the spec writer into backend and frontend skills ([f952011](https://github.com/centralcmd/odyssey/commit/f952011559547eb8561b20b7532be6d90f011fa1))
* require a milestone decision when filing an issue ([dfc8ce7](https://github.com/centralcmd/odyssey/commit/dfc8ce785aae9f29ee88a2ecec3eb406ac57af59))
* update design system ([036a76b](https://github.com/centralcmd/odyssey/commit/036a76bf4900dc7752f78c9f00624ae04b30fb67))
* update design system ([88b870a](https://github.com/centralcmd/odyssey/commit/88b870a46254e23239d89c1a96d9534d1cb36204))
* update design system ([3994682](https://github.com/centralcmd/odyssey/commit/3994682abc5a7121d6af8191c75d1e4f705d8e93))
* update design system ([9762e8c](https://github.com/centralcmd/odyssey/commit/9762e8c3f6a3df6e08c3ef7682f3e088f28b6614))
* update design system ([05ce3a3](https://github.com/centralcmd/odyssey/commit/05ce3a3224c7e06a4feb94c7764bd8f846142289))
* update design system ([2c5eabb](https://github.com/centralcmd/odyssey/commit/2c5eabbb0fa57156b067d11ca129cdd12705ca07))
* update design system ([c6a4a23](https://github.com/centralcmd/odyssey/commit/c6a4a23471cacc928d94394390bcbbd500042b50))
* update design system ([2391b99](https://github.com/centralcmd/odyssey/commit/2391b99dca29253d151929a4f99436993e60e9b5))


### CI/CD

* Bump the actions group with 3 updates ([102ecd4](https://github.com/centralcmd/odyssey/commit/102ecd4be87e2349a9fe2e0bc8e23a403fd61acd))
* Bump the docker group across 3 directories with 3 updates ([487f49a](https://github.com/centralcmd/odyssey/commit/487f49ab87c5840c7f8c2b111e00b4a9b20e31f7))
* stop Microsoft.NET.Test.Sdk landing in two dependabot groups ([18f04c5](https://github.com/centralcmd/odyssey/commit/18f04c57761eeb5cfd7b65efa1b74f071e76b933))

## [0.31.0](https://github.com/centralcmd/odyssey/compare/v0.30.0...v0.31.0) (2026-09-18)


### Features

* **client:** drop the visible filename caption from journal photo tiles ([#113](https://github.com/centralcmd/odyssey/issues/113)) ([f1595ff](https://github.com/centralcmd/odyssey/commit/f1595ff9e07e051581d1dd84269ddeefb70e6b9f))


### Bug Fixes

* **api:** evict the finance-caps entry for the insurance request caps ([#114](https://github.com/centralcmd/odyssey/issues/114)) ([22c4508](https://github.com/centralcmd/odyssey/commit/22c450897136c4f170c9a4c1c562dca2df5c4a02))


### Documentation

* update design system ([c74ebc8](https://github.com/centralcmd/odyssey/commit/c74ebc8151d96584fbe3cfdc6339ba08e5023b19))

## [0.30.0](https://github.com/centralcmd/odyssey/compare/v0.29.0...v0.30.0) (2026-09-17)


### Features

* sync the frontend to the task list card and journal entry card ([#111](https://github.com/centralcmd/odyssey/issues/111)) ([3b90421](https://github.com/centralcmd/odyssey/commit/3b90421ec2ba98843f1bcbb182ec6ebfdafd4fd6))


### Documentation

* update design system ([871b2d9](https://github.com/centralcmd/odyssey/commit/871b2d930904f714611bf48654a904c66e130d24))

## [0.29.0](https://github.com/centralcmd/odyssey/compare/v0.28.0...v0.29.0) (2026-09-17)


### Features

* **client:** merchant column and filter, party tile action menu ([#104](https://github.com/centralcmd/odyssey/issues/104)) ([3588d48](https://github.com/centralcmd/odyssey/commit/3588d48ad3e6f9658caea4167c32d5e0db9c2ae2))
* contact profile pictures and organization logos ([#91](https://github.com/centralcmd/odyssey/issues/91)) ([70a6d08](https://github.com/centralcmd/odyssey/commit/70a6d080a67624689d3fb115e60d9785cc850201))
* **infra:** pre-pull the testcontainers images at session start ([5d8bf6f](https://github.com/centralcmd/odyssey/commit/5d8bf6f50d1f27542dd9aac7bff5a11f5ab4116a))
* real net-worth history series for the dashboard chart ([08e74d7](https://github.com/centralcmd/odyssey/commit/08e74d7e09c1e6802420269c64a053c5fbef8bba))
* sync the frontend to the RowActions, Timeline and journal RecordCard design update ([#109](https://github.com/centralcmd/odyssey/issues/109)) ([8fec6db](https://github.com/centralcmd/odyssey/commit/8fec6db525cbd0ba219e99798bfd271b137e43a7))
* user profile pictures ([#107](https://github.com/centralcmd/odyssey/issues/107)) ([2c00f31](https://github.com/centralcmd/odyssey/commit/2c00f315216b7d0edec47ab977000241661cca08))


### Bug Fixes

* **api:** resolve file attribution ids to display names ([#108](https://github.com/centralcmd/odyssey/issues/108)) ([41ed051](https://github.com/centralcmd/odyssey/commit/41ed0514611baa5ed4f9eeb7cba90facaff3d7e5))
* **client:** compute dashboard net worth from the totals endpoint ([#89](https://github.com/centralcmd/odyssey/issues/89)) ([55ea77d](https://github.com/centralcmd/odyssey/commit/55ea77dcfb002652937c79f86ec121b768092c22))
* **client:** pin the informational chart strokes to device space ([74dbb8b](https://github.com/centralcmd/odyssey/commit/74dbb8b20ab307e1c80b4a22039e3df135ec0ed2)), closes [#102](https://github.com/centralcmd/odyssey/issues/102)
* **client:** show liability donut amounts unsigned ([#85](https://github.com/centralcmd/odyssey/issues/85)) ([686e6de](https://github.com/centralcmd/odyssey/commit/686e6dea83dc9403fed435ce640207421f447e1c))
* **client:** stroke the informational chart axis at 3:1 ([73b7c09](https://github.com/centralcmd/odyssey/commit/73b7c09a1b40e65eaed72a5da86a9e08e8415f78)), closes [#97](https://github.com/centralcmd/odyssey/issues/97)
* **core:** key net worth off the open/closed term, not Archived ([#105](https://github.com/centralcmd/odyssey/issues/105)) ([faaaa39](https://github.com/centralcmd/odyssey/commit/faaaa392d0057fbcdfcb83dea580b9d9b87ec007))
* **infra:** build the compose stack behind TLS interception ([#100](https://github.com/centralcmd/odyssey/issues/100)) ([d295469](https://github.com/centralcmd/odyssey/commit/d295469284e21d8896964f7ed1670c3efab26bf1))
* **infra:** make the session hook detect the SDK instead of assuming a path ([ccfa814](https://github.com/centralcmd/odyssey/commit/ccfa81422c4b85b5b98663b9e7a38528050cc76e))


### Documentation

* correct the private static field naming rule ([17622b7](https://github.com/centralcmd/odyssey/commit/17622b7c1309db0904e9b81ecc2a739f4dd72155))
* record the expanded environment-configuration script ([cec8ef8](https://github.com/centralcmd/odyssey/commit/cec8ef850b3e15b1f0ab4204e9b0fa961544523e))
* update design system ([1182d01](https://github.com/centralcmd/odyssey/commit/1182d0132938bfe7169b0a384b5d1f0497cdcffe))
* update design system ([753c218](https://github.com/centralcmd/odyssey/commit/753c21858ef991c0683954b8aee55a24e3d794fd))
* update design system ([3e50428](https://github.com/centralcmd/odyssey/commit/3e50428abad1a2731d13ebff7135d403abdb2391))
* update design system ([56d6f3f](https://github.com/centralcmd/odyssey/commit/56d6f3f6437a911a395caf7ae759138a600cfdb3))
* update design system ([7653b7e](https://github.com/centralcmd/odyssey/commit/7653b7e66489971f1ff77d0628173392da92ef34))
* update design system ([3371703](https://github.com/centralcmd/odyssey/commit/3371703812b90d54a1281dae3caaacb71f81f8c2))
* update design system ([5234c6e](https://github.com/centralcmd/odyssey/commit/5234c6e9345ee3ba8a2b425ff91eee4654fafc75))

## [0.28.0](https://github.com/centralcmd/odyssey/compare/v0.27.0...v0.28.0) (2026-09-14)


### Features

* **migrations:** drop the issue [#75](https://github.com/centralcmd/odyssey/issues/75) change-archive tables ([53a76a2](https://github.com/centralcmd/odyssey/commit/53a76a2deed4b709e36906eda7763466c585e314)), closes [#78](https://github.com/centralcmd/odyssey/issues/78)

## [0.27.0](https://github.com/centralcmd/odyssey/compare/v0.26.0...v0.27.0) (2026-09-14)


### ⚠ BREAKING CHANGES

* **core:** identify a budget item by its transaction tag

### Features

* **client:** mark required fields only and add card select ([6e381a4](https://github.com/centralcmd/odyssey/commit/6e381a4c229c820188334a973bfda9d55fb26f6a))
* **client:** sync record body and transaction dialog to design system ([c23c42d](https://github.com/centralcmd/odyssey/commit/c23c42d11f82af84ae56d956ddc0cac8d0d0533f))
* **core:** identify a budget item by its transaction tag ([f1204f1](https://github.com/centralcmd/odyssey/commit/f1204f165ed265e74277fc8dc62c77d09729e820))


### Bug Fixes

* **client:** expose required state to assistive tech and fix card select keys ([4365166](https://github.com/centralcmd/odyssey/commit/43651668f0a34db09d336accda0a9c480193e25f))


### Documentation

* update design system ([b0da16e](https://github.com/centralcmd/odyssey/commit/b0da16e583bd7549c179c61349953a3bce481e8b))
* update design system ([551014f](https://github.com/centralcmd/odyssey/commit/551014fff1c55286e2d7cf3a31565276336b5f9c))
* update design system ([351f182](https://github.com/centralcmd/odyssey/commit/351f182dc756a926c6d597560781973e9faa1c7b))


### CI/CD

* bump anthropics/claude-code-action in the actions group ([dfaec2c](https://github.com/centralcmd/odyssey/commit/dfaec2c2e92526abb4de75081d074cb1affd3967))
* bump the docker group across 3 directories with 3 updates ([8b9fcb8](https://github.com/centralcmd/odyssey/commit/8b9fcb87f20cf5128e6c2eb435f48d3ecbfca727))

## [0.26.0](https://github.com/centralcmd/odyssey/compare/v0.25.0...v0.26.0) (2026-09-11)


### Features

* **api:** export insurance, contracts, tax statements and subscriptions ([efc1cf7](https://github.com/centralcmd/odyssey/commit/efc1cf7662824dccda371c8eb09a4e1ca930a7ca))


### Bug Fixes

* **client:** make OdsTypeSelect's popup a real listbox ([6807e84](https://github.com/centralcmd/odyssey/commit/6807e840ef7ce78ac68f0304e2859c4cc4f8a069))


### Documentation

* update design system ([7b019e7](https://github.com/centralcmd/odyssey/commit/7b019e722778260b7e1208faf45074b6200d4ec1))

## [0.25.0](https://github.com/centralcmd/odyssey/compare/v0.24.0...v0.25.0) (2026-09-11)


### Features

* **core:** contact aliases and life-cycle dates ([772c04e](https://github.com/centralcmd/odyssey/commit/772c04eaf140e39f19067508c80c50da70b97f01))
* **core:** name an account term by its label, and cut TermKind to three ([cc47400](https://github.com/centralcmd/odyssey/commit/cc474000dc4aa9bb10b54c044ce33757d7557dac))
* label an organization's contact methods with an organization vocabulary ([126fd9c](https://github.com/centralcmd/odyssey/commit/126fd9c8bef098d6eba134d2d1a0f677d12bf15a))


### Bug Fixes

* **client:** stop re-signing a liability's interest rate ([#55](https://github.com/centralcmd/odyssey/issues/55)) ([0d3fb8f](https://github.com/centralcmd/odyssey/commit/0d3fb8f36052248744c1f4908ca47d8d109950a3))


### Refactoring

* **core:** remove unused contact relationship type ([bfbb518](https://github.com/centralcmd/odyssey/commit/bfbb518fe278e0dd34760844a561863058c03f75))
* **data:** drop dead columns, fix contact uid collation, retune indexes ([#46](https://github.com/centralcmd/odyssey/issues/46)) ([5850de2](https://github.com/centralcmd/odyssey/commit/5850de2060018ae10814e7a9a2e2342a639bb374))


### Documentation

* update design system ([0dd8b33](https://github.com/centralcmd/odyssey/commit/0dd8b33697646bf8bc9ac042bd4878b38b258532))

## [0.24.0](https://github.com/centralcmd/odyssey/compare/v0.23.1...v0.24.0) (2026-09-08)


### Features

* a picker that can select a contact or a tag can create one ([330c7c8](https://github.com/centralcmd/odyssey/commit/330c7c8d7c449860136b1c914f503694ab89abaa))

## [0.23.1](https://github.com/centralcmd/odyssey/compare/v0.23.0...v0.23.1) (2026-09-08)


### Documentation

* explain the aspire dashboard's dev-certificate banner on linux ([6d4c95c](https://github.com/centralcmd/odyssey/commit/6d4c95c65852b8cabbe2acf01b440960ce6b574e))
* update design system ([42bd158](https://github.com/centralcmd/odyssey/commit/42bd158e712bf3420e1515162d39225ec6126d71))

## [0.23.0](https://github.com/centralcmd/odyssey/compare/v0.22.0...v0.23.0) (2026-09-06)


### Features

* a money value is edited as one control with its currency ([bcfa9b1](https://github.com/centralcmd/odyssey/commit/bcfa9b10baf0b69d69722e82b8a906c297a518f0))


### CI/CD

* bump anthropics/claude-code-action in the actions group ([cd24b96](https://github.com/centralcmd/odyssey/commit/cd24b96979361297cd064bc0d83d4a8ab86d63bc))
* bump nginxinc/nginx-unprivileged ([eb60a5c](https://github.com/centralcmd/odyssey/commit/eb60a5c01105e580b29c1690029236303cb244f2))

## [0.22.0](https://github.com/centralcmd/odyssey/compare/v0.21.0...v0.22.0) (2026-09-02)


### ⚠ BREAKING CHANGES

* a policy party is written one at a time and carries its term
* an insurance policy carries four link collections

### Features

* a policy party is written one at a time and carries its term ([8513433](https://github.com/centralcmd/odyssey/commit/851343378813b0e950eb57139c55edf07dc00d56))
* an insurance policy carries four link collections ([0cbc3cf](https://github.com/centralcmd/odyssey/commit/0cbc3cfdfae7727a6796e2f68582d98f7747d24a))


### Documentation

* update design system ([16a3c3b](https://github.com/centralcmd/odyssey/commit/16a3c3b84550fb278f99fb02a168db918ef1415b))

## [0.21.0](https://github.com/centralcmd/odyssey/compare/v0.20.0...v0.21.0) (2026-09-01)


### ⚠ BREAKING CHANGES

* an insurance document belongs to a renewal period

### Features

* an insurance document belongs to a renewal period ([05ba3f2](https://github.com/centralcmd/odyssey/commit/05ba3f2de8b2494ccbfe61ef9a91f8b1d376e7dc))


### Documentation

* update design system ([3b44ffe](https://github.com/centralcmd/odyssey/commit/3b44ffe412a1e013f859d40b1d7652e539f8aa73))

## [0.20.0](https://github.com/centralcmd/odyssey/compare/v0.19.0...v0.20.0) (2026-09-01)


### Features

* **client:** flatten the record lists the design system stopped expanding ([8fc9bc5](https://github.com/centralcmd/odyssey/commit/8fc9bc55ad1306a2cc16de127aa75c453275b523))

## [0.19.0](https://github.com/centralcmd/odyssey/compare/v0.18.1...v0.19.0) (2026-08-31)


### Features

* **client:** extend the RecordCard rollout to Budgets and Tax statements ([#21](https://github.com/centralcmd/odyssey/issues/21)) ([6995282](https://github.com/centralcmd/odyssey/commit/69952820f93196051c1db2512b16c52478788b19))
* roll out the design system's RecordCard pattern across the four record lists ([#19](https://github.com/centralcmd/odyssey/issues/19)) ([c080108](https://github.com/centralcmd/odyssey/commit/c08010869bf0bc4a9971893406ee25137752b816))


### Documentation

* update design system ([f7816ca](https://github.com/centralcmd/odyssey/commit/f7816ca4c7bee9305f2a444b59ec8e95d4aeeba3))
* update design system ([0ee3635](https://github.com/centralcmd/odyssey/commit/0ee363568a88d94214f7fb5d59348c181e9d3615))
* update design system ([051effc](https://github.com/centralcmd/odyssey/commit/051effc83286570028f98ab53f57db8b4546884d))

## [0.18.1](https://github.com/centralcmd/odyssey/compare/v0.18.0...v0.18.1) (2026-08-31)


### Bug Fixes

* **client:** stop the first-run gate chain falling through ([#15](https://github.com/centralcmd/odyssey/issues/15)) ([40240df](https://github.com/centralcmd/odyssey/commit/40240df61a7701da4fe53d81ced575c9888c381b))

## [0.18.0](https://github.com/centralcmd/odyssey/compare/v0.17.0...v0.18.0) (2026-08-31)


### Features

* **infra:** support a private localhost-only deployment ([#12](https://github.com/centralcmd/odyssey/issues/12)) ([575908e](https://github.com/centralcmd/odyssey/commit/575908e6000eb96c6cf4ff7cf05f0096fed1a6ee))


### Bug Fixes

* SELinux Caddyfile mount, and identity startup guards that cried wolf on every boot ([#14](https://github.com/centralcmd/odyssey/issues/14)) ([f7b71b0](https://github.com/centralcmd/odyssey/commit/f7b71b0017e707979d641e0ef4107fb4ebc08a32))

## [0.17.0](https://github.com/centralcmd/odyssey/compare/v0.16.1...v0.17.0) (2026-08-30)


### Features

* **config:** move the SMTP transport into System settings ([e86ef35](https://github.com/centralcmd/odyssey/commit/e86ef35cf611dd6e35c69507cf2c4fd9fc8e6021))


### Bug Fixes

* harden the prod env template and drop the config adoption step ([#6](https://github.com/centralcmd/odyssey/issues/6)) ([f0be123](https://github.com/centralcmd/odyssey/commit/f0be123fbe858c39cc37dec5062f55df0ce71957))


### Documentation

* update design system ([d6225af](https://github.com/centralcmd/odyssey/commit/d6225af798efdd611e324e359c3530e82eef70d1))

## [0.16.1](https://github.com/centralcmd/odyssey/compare/v0.16.0...v0.16.1) (2026-08-29)


### Bug Fixes

* **config:** leave the example IMAGE_TAG empty instead of a stale pin ([2eec883](https://github.com/centralcmd/odyssey/commit/2eec883feeb7de27f99e26f3785a31caf0730770))

## 0.16.0 (2026-08-29)

Initial public release.

Odyssey is a .NET 10 full-stack personal finance application — an ASP.NET Core API, a
Blazor WebAssembly client, and a single EF Core model over MariaDB, covering accounts,
transactions, budgets, insurance policies, subscriptions, tax statements, and a journal
with tasks, photos, calendars and contacts.

This is the first commit of the public repository. Development before this point happened
in a private repository and its history is not carried over, so this entry stands in for
every release up to and including 0.16.0 rather than restating them. The version is
continuous with that work — the assemblies, the container image tags and `/healthz` all
report 0.16.0 — so nothing here is a renumbering.

Subsequent entries are generated by release-please and will appear above this one.
