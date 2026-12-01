// Prikazuje se kad server vrati 401: vodi na postojeći login ekran (IDN tim), ništa drugo ne radi.
// Običan link, da komponenta ne zavisi od rutera; sesija je u kolačiću, pa je ponovno učitavanje bezbedno.
export default function SignInPrompt() {
  return (
    <p className="labs-signin">
      <a href="/login">Prijavite se</a> svojim nalogom, pa pokušajte ponovo.
    </p>
  )
}
