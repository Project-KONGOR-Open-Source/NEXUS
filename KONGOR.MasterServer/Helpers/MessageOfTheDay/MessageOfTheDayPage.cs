namespace KONGOR.MasterServer.Helpers.MessageOfTheDay;

/// <summary>
///     Decides which message of the day items show, and renders the page the client's home page panel loads: a carousel of cards over the game, each opening a full article.
/// </summary>
public static partial class MessageOfTheDayPage
{
    /// <summary>
    ///     The items that are published and not yet expired at the given moment, newest first.
    /// </summary>
    public static List<MessageOfTheDayItem> Visible(IEnumerable<MessageOfTheDayItem> items, DateTimeOffset now)
        => [.. items.Where(item => item.Published <= now && (item.Expires is null || item.Expires > now)).OrderByDescending(item => item.Published)];

    /// <summary>
    ///     The address of an item's picture, which carries a version of the picture itself, so that a changed picture gets a new address and an address can be cached for good.
    /// </summary>
    public static string PictureAddress(MessageOfTheDayItem item)
        => $"/motd/pictures/{item.ID}?version={Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(item.Picture)))[..12]}";

    /// <summary>
    ///     Puts the address of the web portal in place of its placeholder in an item's body, or leaves out every paragraph with the placeholder if there is no address, because its link would lead nowhere.
    /// </summary>
    public static MessageOfTheDayItem LinkToPortal(MessageOfTheDayItem item, string? portalURL)
        => item with { Body = string.IsNullOrWhiteSpace(portalURL) ? PortalParagraphPattern().Replace(item.Body, string.Empty) : item.Body.Replace("{PORTAL}", portalURL.TrimEnd('/')) };

    [GeneratedRegex(@"<p>(?:(?!</p>).)*\{PORTAL\}.*?</p>", RegexOptions.Singleline)]
    private static partial Regex PortalParagraphPattern();

    /// <summary>
    ///     Renders the page for the given items, in the order given.
    ///     The items travel as JSON inside the page, which the default encoder escapes so that no markup in them can end the script element.
    /// </summary>
    public static string Render(IReadOnlyList<MessageOfTheDayItem> items)
    {
        string data = JsonSerializer.Serialize(items.Select(item => new { title = item.Title, subtitle = item.Subtitle, body = item.Body, picture = PictureAddress(item) }));

        return
        $$$"""
            <!DOCTYPE html>
            <html>
            <head>
                <meta charset="utf-8" />
                <title>Message Of The Day</title>
                <style>
                    @font-face { font-family: "Ubuntu Sans"; src: url("/fonts/ubuntu-regular.ttf"); font-weight: 400; }
                    @font-face { font-family: "Ubuntu Sans"; src: url("/fonts/ubuntu-medium.ttf"); font-weight: 500; }
                    @font-face { font-family: "Ubuntu Sans"; src: url("/fonts/ubuntu-bold.ttf"); font-weight: 700; }
                    @font-face { font-family: "Ubuntu Sans Mono"; src: url("/fonts/ubuntu-mono-regular.ttf"); font-weight: 400; }
                    @font-face { font-family: "Ubuntu Sans Mono"; src: url("/fonts/ubuntu-mono-bold.ttf"); font-weight: 700; }
                    * { margin: 0; padding: 0; box-sizing: border-box; }
                    html, body { width: 100%; height: 100%; overflow: hidden; background: transparent; font-family: "Ubuntu Sans", sans-serif; color: #e8d4b0; user-select: none; }
                    .frame { position: relative; width: 100%; height: 100%; }
                    .viewport { position: absolute; top: 6%; right: 7%; bottom: 12%; left: 7%; }
                    .track { position: absolute; top: 0; right: 0; bottom: 0; left: 0; display: flex; }
                    .slot { flex: 0 0 33.33%; }
                    .card { position: relative; flex: 0 0 33.33%; border-radius: 6px; overflow: hidden; background: #241210; border: 1px solid #5a3d24; box-shadow: 0 4px 14px rgba(0, 0, 0, 0.6); cursor: pointer; transform: scale(0.84); opacity: 0.55; transition: transform 0.4s, opacity 0.4s; }
                    .card.centre { transform: scale(1.04); opacity: 1; z-index: 1; border-color: #c8a060; box-shadow: 0 6px 24px rgba(0, 0, 0, 0.8); }
                    .card:hover { opacity: 0.85; }
                    .card.centre:hover { opacity: 1; border-color: #f0c878; }
                    .picture { position: absolute; top: 0; right: 0; bottom: 0; left: 0; background-size: cover; background-position: center; }
                    .words { position: absolute; left: 0; right: 0; bottom: 0; padding: 18% 6% 5%; background: linear-gradient(transparent, rgba(10, 4, 3, 0.92) 45%); }
                    .words h2 { margin-bottom: 0.25em; font-size: 1.5vw; font-weight: 700; color: #f4dfb4; text-shadow: 1px 1px 3px #000; }
                    .words p { font-size: 1.05vw; color: #c8ac84; }
                    .arrow { position: absolute; top: 33%; width: 5.5%; height: 22%; color: #f0d090; display: flex; align-items: center; justify-content: center; cursor: pointer; z-index: 2; filter: drop-shadow(0 0 3px rgba(0, 0, 0, 0.95)) drop-shadow(0 2px 6px rgba(0, 0, 0, 0.8)); transition: color 0.2s, transform 0.2s; }
                    .arrow svg { width: 100%; height: 100%; }
                    .arrow:hover { color: #fff0c8; transform: scale(1.12); }
                    .arrow.left { left: 0.5%; }
                    .arrow.right { right: 0.5%; }
                    .dots { position: absolute; bottom: 4%; left: 0; right: 0; display: flex; justify-content: center; gap: 0.6vw; }
                    .dots span { width: 0.6vw; height: 0.6vw; border-radius: 50%; background: rgba(90, 61, 36, 0.9); box-shadow: 0 0 3px rgba(0, 0, 0, 0.9); transition: background 0.3s; }
                    .dots span.on { background: #e0b060; }
                    .hidden { display: none; }
                    .article { position: absolute; top: 0; right: 0; bottom: 0; left: 0; display: none; flex-direction: column; z-index: 5; }
                    .article.open { display: flex; }
                    .reading .viewport, .reading .arrow, .reading .dots { visibility: hidden; }
                    .surface { position: absolute; top: 0; right: 0; bottom: 0; left: 0; overflow: hidden; background: var(--surface, #160807); }
                    .ember { position: absolute; bottom: -1vw; border-radius: 50%; background: var(--glow, #ffb45a); box-shadow: 0 0 0.6vw 0.2vw var(--glow, #ffb45a); opacity: 0; animation: rise linear infinite; }
                    @keyframes rise { 0% { transform: translate(0, 0); opacity: 0; } 12% { opacity: 0.7; } 60% { opacity: 0.4; } 100% { transform: translate(var(--drift), -36vw); opacity: 0; } }
                    .edge { position: absolute; width: 100%; height: 100%; fill: none; stroke: var(--glow, #ffb45a); pointer-events: none; }
                    .back { position: absolute; top: 5%; left: 2%; z-index: 2; display: flex; align-items: center; gap: 0.4em; padding: 0.5vw 1.4vw 0.5vw 0.8vw; border-radius: 999px; background: var(--back-background, rgba(20, 8, 6, 0.6)); border: 2px solid var(--back-border, #8a6a40); color: var(--back-text, #f0d090); font-size: 1.3vw; font-weight: 500; cursor: pointer; transition: filter 0.2s; }
                    .back svg { width: 1.3em; height: 1.3em; }
                    .back:hover { filter: brightness(1.35); }
                    .scroll { position: relative; flex: 1 1 auto; margin: 1.2vw; overflow-y: auto; padding: 5% 0 2%; }
                    .column { width: 66%; margin: 0 auto; }
                    .heading { padding-bottom: 1.2em; margin-bottom: 1.2em; border-bottom: 1px solid var(--back-border, #5a3d24); }
                    .heading h1 { margin-bottom: 0.2em; font-size: 2.6vw; line-height: 1.15; font-weight: 700; color: #f4dfb4; text-shadow: 1px 1px 4px rgba(0, 0, 0, 0.6); }
                    .heading p { font-size: 1.4vw; color: #d0b890; }
                    .body { font-size: 1.3vw; line-height: 1.65; color: #ead6b4; user-select: text; }
                    .body p, .body ul, .body ol, .body pre { margin-bottom: 0.8em; }
                    .body > :last-child { margin-bottom: 0; }
                    .body ul, .body ol { padding-left: 1.4em; }
                    .body code, .body pre { font-family: "Ubuntu Sans Mono", monospace; font-size: 0.92em; }
                    .body code { padding: 0.1em 0.35em; border-radius: 4px; background: rgba(0, 0, 0, 0.35); }
                    .body pre { padding: 0.8em 1em; border-radius: 6px; background: rgba(0, 0, 0, 0.4); border: 1px solid rgba(138, 106, 64, 0.35); white-space: pre-wrap; overflow-wrap: anywhere; }
                    .body pre code { padding: 0; background: none; font-size: 1em; }
                    .body a { color: #6ad0f5; text-decoration: none; }
                    .body a:hover { text-decoration: underline; }
                </style>
            </head>
            <body>
                <div class="frame">
                    <div class="arrow left"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"><polyline points="15 4 7 12 15 20"/></svg></div>
                    <div class="viewport"><div class="track"></div></div>
                    <div class="arrow right"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"><polyline points="9 4 17 12 9 20"/></svg></div>
                    <div class="dots"></div>
                    <div class="article">
                        <div class="surface"></div>
                        <svg class="edge"><path opacity="0.22"/><path opacity="0.55"/><path/></svg>
                        <div class="back"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"><polyline points="15 4 7 12 15 20"/></svg>Back</div>
                        <div class="scroll"><div class="column">
                            <div class="heading"><h1></h1><p></p></div>
                            <div class="body"></div>
                        </div></div>
                    </div>
                </div>
                <script type="application/json" id="motd-items">{{{data}}}</script>
                <script>
                    (function () {
                        var items = JSON.parse(document.getElementById('motd-items').textContent);
                        var frame = document.querySelector('.frame');
                        var track = frame.querySelector('.track');
                        var dots = frame.querySelector('.dots');
                        var arrows = frame.querySelectorAll('.arrow');
                        var article = frame.querySelector('.article');
                        var surface = article.querySelector('.surface');
                        var edge = article.querySelectorAll('.edge path');
                        var points = [];
                        var waves = 0;
                        var unit = 1;
                        var centre = 0;
                        var hovering = false;

                        // Nothing At All Shows Without Items, And Arrows And Dots Only Show When There Is Something To Move To
                        if (items.length === 0) {
                            frame.classList.add('hidden');
                            return;
                        }

                        if (items.length === 1) {
                            arrows.forEach(function (arrow) { arrow.classList.add('hidden'); });
                            dots.classList.add('hidden');
                        }

                        // The Average Colours Of The Picture's Upper And Lower Halves Become The Colours Of The Article, Its Back Button, Its Edge, And Its Embers
                        function colourArticle(address) {
                            var picture = new Image();
                            picture.onload = function () {
                                var canvas = document.createElement('canvas');
                                canvas.width = 8;
                                canvas.height = 8;
                                var context = canvas.getContext('2d');
                                context.drawImage(picture, 0, 0, 8, 8);
                                var pixels = context.getImageData(0, 0, 8, 8).data;
                                function average(fromRow, toRow) {
                                    var red = 0, green = 0, blue = 0, count = 0;
                                    for (var row = fromRow; row < toRow; row++) {
                                        for (var column = 0; column < 8; column++) {
                                            var index = (row * 8 + column) * 4;
                                            red += pixels[index];
                                            green += pixels[index + 1];
                                            blue += pixels[index + 2];
                                            count++;
                                        }
                                    }
                                    return [red / count, green / count, blue / count];
                                }
                                function darken(colour, factor) { return colour.map(function (value) { return Math.round(value * factor); }); }
                                function lighten(colour, amount) { return colour.map(function (value) { return Math.round(value + (255 - value) * amount); }); }
                                // Pictures Differ In Brightness And In Strength Of Colour, So Every Average Loses Half Of Its Grey And Is Brought To The Same Brightness
                                function strengthen(colour) {
                                    var grey = Math.min(colour[0], colour[1], colour[2]) / 2;
                                    var highest = Math.max(1, Math.max(colour[0], colour[1], colour[2]) - grey);
                                    return colour.map(function (value) { return Math.round((value - grey) * 235 / highest); });
                                }
                                function css(colour) { return 'rgb(' + colour.join(',') + ')'; }
                                var upper = strengthen(average(0, 4));
                                var lower = strengthen(average(4, 8));
                                article.style.setProperty('--surface', 'linear-gradient(160deg, ' + css(darken(upper, 0.3)) + ' 0%, ' + css(darken(lower, 0.17)) + ' 55%, #0e0605 100%)');
                                article.style.setProperty('--back-background', css(darken(upper, 0.18)));
                                article.style.setProperty('--back-border', css(lighten(darken(upper, 0.6), 0.15)));
                                article.style.setProperty('--back-text', css(lighten(upper, 0.7)));
                                article.style.setProperty('--glow', css(lighten(upper, 0.2)));
                            };
                            picture.src = address;
                        }

                        // The Edge Is A Rounded Rectangle Walked Clockwise, Kept As Points With The Directions Which Lead Out Of It
                        function measureEdge() {
                            var width = article.clientWidth;
                            var margin = width * 0.007;
                            var radius = width * 0.015;
                            var right = width - margin;
                            var bottom = article.clientHeight - margin;
                            var corner = 'A' + radius + ' ' + radius + ' 0 0 1 ';
                            var path = edge[0];
                            path.setAttribute('d', 'M' + (margin + radius) + ' ' + margin + 'H' + (right - radius) + corner + right + ' ' + (margin + radius) + 'V' + (bottom - radius) + corner + (right - radius) + ' ' + bottom
                                + 'H' + (margin + radius) + corner + margin + ' ' + (bottom - radius) + 'V' + (margin + radius) + corner + (margin + radius) + ' ' + margin);
                            var length = path.getTotalLength();
                            unit = width / 1000;
                            waves = Math.round(length / (80 * unit));
                            points = [];
                            for (var index = 0; index < waves * 12; index++) {
                                var at = length * index / (waves * 12);
                                var point = path.getPointAtLength(at);
                                var before = path.getPointAtLength((at - 1 + length) % length);
                                var after = path.getPointAtLength((at + 1) % length);
                                var distance = Math.hypot(after.x - before.x, after.y - before.y);
                                points.push({ x: point.x, y: point.y, outX: (after.y - before.y) / distance, outY: (before.x - after.x) / distance });
                            }
                            edge[0].style.strokeWidth = 5 * unit;
                            edge[1].style.strokeWidth = 1.2 * unit;
                            edge[2].style.strokeWidth = 1.7 * unit;
                        }

                        // Two Waves Of Different Lengths Travel Clockwise Along The Edge, And Each Fits It A Whole Number Of Times, So That Its Ends Meet
                        function rippledEdge(seconds, count, height, speed) {
                            var slowCount = Math.round(count * 0.38);
                            return points.map(function (point, index) {
                                var turn = 2 * Math.PI * index / points.length;
                                var push = unit * height * (Math.sin(count * turn - speed * seconds) + 0.62 * Math.sin(slowCount * turn - 0.58 * speed * seconds));
                                return (index === 0 ? 'M' : 'L') + (point.x + point.outX * push).toFixed(1) + ' ' + (point.y + point.outY * push).toFixed(1);
                            }).join('') + 'Z';
                        }

                        // The Edge Only Moves While An Article Is Open, So That The Carousel Is Not Drawn Again And Again For Nothing
                        function ripple(time) {
                            if (!article.classList.contains('open'))
                                return;
                            var outline = rippledEdge(time / 1000, waves, 2.4, 1.9);
                            edge[0].setAttribute('d', outline);
                            edge[1].setAttribute('d', rippledEdge(time / 1000, Math.round(waves * 0.8), 2.6, 1.3));
                            edge[2].setAttribute('d', outline);
                            surface.style.clipPath = 'path("' + outline + '")';
                            requestAnimationFrame(ripple);
                        }

                        function openArticle(item) {
                            article.style.removeProperty('--surface');
                            article.querySelector('h1').textContent = item.title;
                            article.querySelector('.heading p').textContent = item.subtitle;
                            article.querySelector('.body').innerHTML = item.body;
                            article.querySelector('.scroll').scrollTop = 0;
                            colourArticle(item.picture);
                            article.classList.add('open');
                            frame.classList.add('reading');
                            measureEdge();
                            requestAnimationFrame(ripple);
                        }

                        function closeArticle() {
                            article.classList.remove('open');
                            frame.classList.remove('reading');
                        }

                        function move(step) {
                            centre = (centre + step + items.length) % items.length;
                            render();
                        }

                        // Three Slots: The Previous, The Centre, And The Next Card; With Two Items The Previous Slot Stays Empty, With One Both Do, So No Card Repeats
                        function render() {
                            track.innerHTML = '';
                            dots.innerHTML = '';
                            [-1, 0, 1].forEach(function (offset) {
                                var empty = (items.length < 3 && offset === -1) || (items.length < 2 && offset === 1);
                                if (empty) {
                                    var slot = document.createElement('div');
                                    slot.className = 'slot';
                                    track.appendChild(slot);
                                    return;
                                }
                                var item = items[(centre + offset + items.length) % items.length];
                                var card = document.createElement('div');
                                card.className = 'card' + (offset === 0 ? ' centre' : '');
                                var picture = document.createElement('div');
                                picture.className = 'picture';
                                picture.style.backgroundImage = 'url("' + item.picture + '")';
                                var words = document.createElement('div');
                                words.className = 'words';
                                var title = document.createElement('h2');
                                title.textContent = item.title;
                                var subtitle = document.createElement('p');
                                subtitle.textContent = item.subtitle;
                                words.appendChild(title);
                                words.appendChild(subtitle);
                                card.appendChild(picture);
                                card.appendChild(words);
                                card.addEventListener('click', function () {
                                    if (offset === 0) {
                                        openArticle(item);
                                        return;
                                    }
                                    move(offset);
                                });
                                track.appendChild(card);
                            });
                            items.forEach(function (_, index) {
                                var dot = document.createElement('span');
                                if (index === centre)
                                    dot.className = 'on';
                                dots.appendChild(dot);
                            });
                        }

                        frame.addEventListener('mouseenter', function () { hovering = true; });
                        frame.addEventListener('mouseleave', function () { hovering = false; });

                        // The Next Card Moves Into Focus Every 5 Seconds, Unless The Pointer Is Over The Carousel Or An Article Is Open
                        setInterval(function () {
                            if (hovering || article.classList.contains('open') || items.length < 2)
                                return;
                            move(1);
                        }, 5000);

                        frame.querySelector('.arrow.left').addEventListener('click', function () { move(-1); });
                        frame.querySelector('.arrow.right').addEventListener('click', function () { move(1); });
                        frame.querySelector('.back').addEventListener('click', closeArticle);
                        window.addEventListener('keydown', function (event) {
                            if (event.key === 'Escape')
                                closeArticle();
                        });
                        window.addEventListener('resize', function () {
                            if (article.classList.contains('open'))
                                measureEdge();
                        });

                        for (var count = 0; count < 26; count++) {
                            var ember = document.createElement('span');
                            ember.className = 'ember';
                            ember.style.left = Math.random() * 100 + '%';
                            ember.style.width = ember.style.height = 0.1 + Math.random() * 0.22 + 'vw';
                            ember.style.setProperty('--drift', (Math.random() - 0.4) * 9 + 'vw');
                            ember.style.animationDuration = 7 + Math.random() * 9 + 's';
                            ember.style.animationDelay = -Math.random() * 16 + 's';
                            surface.appendChild(ember);
                        }

                        render();
                    })();
                </script>
            </body>
            </html>
        """;
    }
}
