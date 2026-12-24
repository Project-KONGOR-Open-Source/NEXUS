/* ===========================================================
   PROJECT KONGOR PORTAL — SCROLLING TO RENDERED ELEMENTS

   The browser follows a fragment when the page loads, which is before the elements of the page exist.
   A page therefore asks for its element here, once it has rendered it.
   =========================================================== */

window.Scroll = {
    toElement(id) {
        const element = document.getElementById(id);
        if (element === null) return;

        element.scrollIntoView();

        // while a panel is still opening, the page can be too short for the element to reach the top, so the element is scrolled to again once the panel is open
        const animations = element.closest('.mud-expand-panel')?.getAnimations({ subtree: true }) ?? [];
        if (animations.length > 0) Promise.allSettled(animations.map(animation => animation.finished)).then(() => element.scrollIntoView());
    }
};
