using System.Globalization;
using System.Text;

namespace WeatherAnalyser.Core;

public static class CityLocalizer
{
    public sealed record CityTranslation(
        string CountryCode,
        string CanonicalEn,
        string Es,
        string Fr,
        string De,
        string Pl,
        string Uk,
        string Be,
        string[]? Aliases = null);

    private sealed record CountryTranslation(
        string Code,
        string En,
        string Es,
        string Fr,
        string De,
        string Pl,
        string Uk,
        string Be);

    private static readonly CountryTranslation[] CountryEntries =
    [
        new("US", "United States", "Estados Unidos", "États-Unis", "Vereinigte Staaten", "Stany Zjednoczone", "США", "ЗША"),
        new("GB", "United Kingdom", "Reino Unido", "Royaume-Uni", "Vereinigtes Königreich", "Wielka Brytania", "Велика Британія", "Вялікабрытанія"),
        new("CA", "Canada", "Canadá", "Canada", "Kanada", "Kanada", "Канада", "Канада"),
        new("AU", "Australia", "Australia", "Australie", "Australien", "Australia", "Австралія", "Аўстралія"),
        new("IE", "Ireland", "Irlanda", "Irlande", "Irland", "Irlandia", "Ірландія", "Ірландыя"),
        new("NZ", "New Zealand", "Nueva Zelanda", "Nouvelle-Zélande", "Neuseeland", "Nowa Zelandia", "Нова Зеландія", "Новая Зеландыя"),
        new("ES", "Spain", "España", "Espagne", "Spanien", "Hiszpania", "Іспанія", "Іспанія"),
        new("MX", "Mexico", "México", "Mexique", "Mexiko", "Meksyk", "Мексика", "Мексіка"),
        new("AR", "Argentina", "Argentina", "Argentine", "Argentinien", "Argentyna", "Аргентина", "Аргенціна"),
        new("CO", "Colombia", "Colombia", "Colombie", "Kolumbien", "Kolumbia", "Колумбія", "Калумбія"),
        new("PE", "Peru", "Perú", "Pérou", "Peru", "Peru", "Перу", "Перу"),
        new("CL", "Chile", "Chile", "Chili", "Chile", "Chile", "Чилі", "Чылі"),
        new("VE", "Venezuela", "Venezuela", "Venezuela", "Venezuela", "Wenezuela", "Венесуела", "Венесуэла"),
        new("EC", "Ecuador", "Ecuador", "Équateur", "Ecuador", "Ekwador", "Еквадор", "Эквадор"),
        new("UY", "Uruguay", "Uruguay", "Uruguay", "Uruguay", "Urugwaj", "Уругвай", "Уругвай"),
        new("BO", "Bolivia", "Bolivia", "Bolivie", "Bolivien", "Boliwia", "Болівія", "Балівія"),
        new("PY", "Paraguay", "Paraguay", "Paraguay", "Paraguay", "Paragwaj", "Парагвай", "Парагвай"),
        new("CU", "Cuba", "Cuba", "Cuba", "Kuba", "Kuba", "Куба", "Куба"),
        new("DO", "Dominican Republic", "República Dominicana", "République dominicaine", "Dominikanische Republik", "Dominikana", "Домініканська Республіка", "Дамініканская Рэспубліка"),
        new("GT", "Guatemala", "Guatemala", "Guatemala", "Guatemala", "Gwatemala", "Гватемала", "Гватэмала"),
        new("CR", "Costa Rica", "Costa Rica", "Costa Rica", "Costa Rica", "Kostaryka", "Коста-Рика", "Коста-Рыка"),
        new("PA", "Panama", "Panamá", "Panama", "Panama", "Panama", "Панама", "Панама"),
        new("FR", "France", "Francia", "France", "Frankreich", "Francja", "Франція", "Францыя"),
        new("BE", "Belgium", "Bélgica", "Belgique", "Belgien", "Belgia", "Бельгія", "Бельгія"),
        new("CH", "Switzerland", "Suiza", "Suisse", "Schweiz", "Szwajcaria", "Швейцарія", "Швейцарыя"),
        new("LU", "Luxembourg", "Luxemburgo", "Luxembourg", "Luxemburg", "Luksemburg", "Люксембург", "Люксембург"),
        new("MC", "Monaco", "Mónaco", "Monaco", "Monaco", "Monako", "Монако", "Манака"),
        new("DE", "Germany", "Alemania", "Allemagne", "Deutschland", "Niemcy", "Німеччина", "Германія"),
        new("AT", "Austria", "Austria", "Autriche", "Österreich", "Austria", "Австрія", "Аўстрыя"),
        new("LI", "Liechtenstein", "Liechtenstein", "Liechtenstein", "Liechtenstein", "Liechtenstein", "Ліхтенштейн", "Ліхтэнштэйн"),
        new("PL", "Poland", "Polonia", "Pologne", "Polen", "Polska", "Польща", "Польшча"),
        new("UA", "Ukraine", "Ucrania", "Ukraine", "Ukraine", "Ukraina", "Україна", "Украіна"),
        new("BY", "Belarus", "Bielorrusia", "Biélorussie", "Belarus", "Białoruś", "Білорусь", "Беларусь"),
        new("IT", "Italy", "Italia", "Italie", "Italien", "Włochy", "Італія", "Італія"),
        new("PT", "Portugal", "Portugal", "Portugal", "Portugal", "Portugalia", "Португалія", "Партугалія"),
        new("NL", "Netherlands", "Países Bajos", "Pays-Bas", "Niederlande", "Holandia", "Нідерланди", "Нідэрланды"),
        new("CZ", "Czechia", "Chequia", "Tchéquie", "Tschechien", "Czechy", "Чехія", "Чэхія"),
        new("SK", "Slovakia", "Eslovaquia", "Slovaquie", "Slowakei", "Słowacja", "Словаччина", "Славакія"),
        new("HU", "Hungary", "Hungría", "Hongrie", "Ungarn", "Węgry", "Угорщина", "Венгрыя"),
        new("RO", "Romania", "Rumania", "Roumanie", "Rumänien", "Rumunia", "Румунія", "Румынія"),
        new("SE", "Sweden", "Suecia", "Suède", "Schweden", "Szwecja", "Швеція", "Швецыя"),
        new("NO", "Norway", "Noruega", "Norvège", "Norwegen", "Norwegia", "Норвегія", "Нарвегія"),
        new("DK", "Denmark", "Dinamarca", "Danemark", "Dänemark", "Dania", "Данія", "Данія"),
        new("FI", "Finland", "Finlandia", "Finlande", "Finnland", "Finlandia", "Фінляндія", "Фінляндыя"),
        new("LT", "Lithuania", "Lituania", "Lituanie", "Litauen", "Litwa", "Литва", "Літва"),
        new("LV", "Latvia", "Letonia", "Lettonie", "Lettland", "Łotwa", "Латвія", "Латвія"),
        new("EE", "Estonia", "Estonia", "Estonie", "Estland", "Estonia", "Естонія", "Эстонія"),
        new("GR", "Greece", "Grecia", "Grèce", "Griechenland", "Grecja", "Греція", "Грэцыя"),
        new("HR", "Croatia", "Croacia", "Croatie", "Kroatien", "Chorwacja", "Хорватія", "Харватыя"),
        new("JP", "Japan", "Japón", "Japon", "Japan", "Japonia", "Японія", "Японія")
    ];

    // Top ~200+ cities by population across countries with supported UI languages (EN, ES, FR, DE, PL, UK, BE).
    private static readonly CityTranslation[] CityEntries =
    [
        // --- United States (EN) ---
        new("US", "New York", "Nueva York", "New York", "New York", "Nowy Jork", "Нью-Йорк", "Нью-Ёрк", ["New York City"]),
        new("US", "Los Angeles", "Los Ángeles", "Los Angeles", "Los Angeles", "Los Angeles", "Лос-Анджелес", "Лос-Анджэлес"),
        new("US", "Chicago", "Chicago", "Chicago", "Chicago", "Chicago", "Чикаго", "Чыкага"),
        new("US", "Houston", "Houston", "Houston", "Houston", "Houston", "Х'юстон", "Х'юстан"),
        new("US", "Phoenix", "Phoenix", "Phoenix", "Phoenix", "Phoenix", "Фінікс", "Фінікс"),
        new("US", "Philadelphia", "Filadelfia", "Philadelphie", "Philadelphia", "Filadelfia", "Філадельфія", "Філадэльфія"),
        new("US", "San Antonio", "San Antonio", "San Antonio", "San Antonio", "San Antonio", "Сан-Антоніо", "Сан-Антоніа"),
        new("US", "San Diego", "San Diego", "San Diego", "San Diego", "San Diego", "Сан-Дієго", "Сан-Дыега"),
        new("US", "Dallas", "Dallas", "Dallas", "Dallas", "Dallas", "Даллас", "Далас"),
        new("US", "San Jose", "San José", "San José", "San José", "San Jose", "Сан-Хосе", "Сан-Хасэ"),
        new("US", "Austin", "Austin", "Austin", "Austin", "Austin", "Остін", "Осцін"),
        new("US", "Jacksonville", "Jacksonville", "Jacksonville", "Jacksonville", "Jacksonville", "Джексонвілл", "Джэксанвіл"),
        new("US", "Fort Worth", "Fort Worth", "Fort Worth", "Fort Worth", "Fort Worth", "Форт-Верт", "Форт-Уэрт"),
        new("US", "Columbus", "Columbus", "Columbus", "Columbus", "Columbus", "Колумбус", "Калумбус"),
        new("US", "San Francisco", "San Francisco", "San Francisco", "San Francisco", "San Francisco", "Сан-Франциско", "Сан-Францыска"),
        new("US", "Charlotte", "Charlotte", "Charlotte", "Charlotte", "Charlotte", "Шарлотт", "Шарлат"),
        new("US", "Indianapolis", "Indianápolis", "Indianapolis", "Indianapolis", "Indianapolis", "Індіанаполіс", "Індыянапаліс"),
        new("US", "Seattle", "Seattle", "Seattle", "Seattle", "Seattle", "Сіетл", "Сіэтл"),
        new("US", "Denver", "Denver", "Denver", "Denver", "Denver", "Денвер", "Дэнвер"),
        new("US", "Washington", "Washington D. C.", "Washington", "Washington", "Waszyngton", "Вашингтон", "Вашынгтон", ["Washington, D.C."]),
        new("US", "Boston", "Boston", "Boston", "Boston", "Boston", "Бостон", "Бостан"),
        new("US", "Nashville", "Nashville", "Nashville", "Nashville", "Nashville", "Нашвілл", "Нэшвіл"),
        new("US", "Detroit", "Detroit", "Détroit", "Detroit", "Detroit", "Детройт", "Дэтройт"),
        new("US", "Portland", "Portland", "Portland", "Portland", "Portland", "Портленд", "Портленд"),
        new("US", "Las Vegas", "Las Vegas", "Las Vegas", "Las Vegas", "Las Vegas", "Лас-Вегас", "Лас-Вегас"),
        new("US", "Miami", "Miami", "Miami", "Miami", "Miami", "Маямі", "Маямі"),
        new("US", "Atlanta", "Atlanta", "Atlanta", "Atlanta", "Atlanta", "Атланта", "Атланта"),
        new("US", "Minneapolis", "Mineápolis", "Minneapolis", "Minneapolis", "Minneapolis", "Міннеаполіс", "Мінеапаліс"),
        new("US", "New Orleans", "Nueva Orleans", "La Nouvelle-Orléans", "New Orleans", "Nowy Orlean", "Новий Орлеан", "Новы Арлеан"),
        new("US", "Baltimore", "Baltimore", "Baltimore", "Baltimore", "Baltimore", "Балтимор", "Балтымар"),

        // --- United Kingdom & Ireland (EN) ---
        new("GB", "London", "Londres", "Londres", "London", "Londyn", "Лондон", "Лондан"),
        new("GB", "Birmingham", "Birmingham", "Birmingham", "Birmingham", "Birmingham", "Бірмінгем", "Бірмінгем"),
        new("GB", "Manchester", "Mánchester", "Manchester", "Manchester", "Manchester", "Манчестер", "Манчэстэр"),
        new("GB", "Leeds", "Leeds", "Leeds", "Leeds", "Leeds", "Лідс", "Лідс"),
        new("GB", "Glasgow", "Glasgow", "Glasgow", "Glasgow", "Glasgow", "Глазго", "Глазга"),
        new("GB", "Liverpool", "Liverpool", "Liverpool", "Liverpool", "Liverpool", "Ліверпуль", "Ліверпуль"),
        new("GB", "Edinburgh", "Edimburgo", "Édimbourg", "Edinburgh", "Edynburg", "Единбург", "Эдынбург"),
        new("GB", "Bristol", "Bristol", "Bristol", "Bristol", "Bristol", "Бристоль", "Брысталь"),
        new("GB", "Sheffield", "Sheffield", "Sheffield", "Sheffield", "Sheffield", "Шеффілд", "Шэфілд"),
        new("GB", "Belfast", "Belfast", "Belfast", "Belfast", "Belfast", "Белфаст", "Белфаст"),
        new("GB", "Cardiff", "Cardiff", "Cardiff", "Cardiff", "Cardiff", "Кардіфф", "Кардыф"),
        new("GB", "Newcastle upon Tyne", "Newcastle", "Newcastle", "Newcastle upon Tyne", "Newcastle upon Tyne", "Ньюкасл-апон-Тайн", "Ньюкасл-апан-Тайн", ["Newcastle"]),
        new("IE", "Dublin", "Dublín", "Dublin", "Dublin", "Dublin", "Дублін", "Дублін"),
        new("IE", "Cork", "Cork", "Cork", "Cork", "Cork", "Корк", "Корк"),

        // --- Canada, Australia, New Zealand (EN / FR) ---
        new("CA", "Toronto", "Toronto", "Toronto", "Toronto", "Toronto", "Торонто", "Таронта"),
        new("CA", "Montreal", "Montreal", "Montréal", "Montreal", "Montreal", "Монреаль", "Манрэаль", ["Montréal"]),
        new("CA", "Vancouver", "Vancouver", "Vancouver", "Vancouver", "Vancouver", "Ванкувер", "Ванкувер"),
        new("CA", "Calgary", "Calgary", "Calgary", "Calgary", "Calgary", "Калгарі", "Калгары"),
        new("CA", "Ottawa", "Ottawa", "Ottawa", "Ottawa", "Ottawa", "Оттава", "Атава"),
        new("CA", "Edmonton", "Edmonton", "Edmonton", "Edmonton", "Edmonton", "Едмонтон", "Эдмантан"),
        new("CA", "Quebec City", "Quebec", "Québec", "Québec", "Quebec", "Квебек", "Квебек", ["Québec"]),
        new("CA", "Winnipeg", "Winnipeg", "Winnipeg", "Winnipeg", "Winnipeg", "Вінніпег", "Вініпег"),
        new("AU", "Sydney", "Sídney", "Sydney", "Sydney", "Sydney", "Сідней", "Сідней"),
        new("AU", "Melbourne", "Melbourne", "Melbourne", "Melbourne", "Melbourne", "Мельбурн", "Мельбурн"),
        new("AU", "Brisbane", "Brisbane", "Brisbane", "Brisbane", "Brisbane", "Брисбен", "Брысбен"),
        new("AU", "Perth", "Perth", "Perth", "Perth", "Perth", "Перт", "Перт"),
        new("AU", "Adelaide", "Adelaida", "Adélaïde", "Adelaide", "Adelaide", "Аделаїда", "Адэлаіда"),
        new("NZ", "Auckland", "Auckland", "Auckland", "Auckland", "Auckland", "Окленд", "Окленд"),
        new("NZ", "Wellington", "Wellington", "Wellington", "Wellington", "Wellington", "Веллінгтон", "Велінгтан"),

        // --- Spain (ES) ---
        new("ES", "Madrid", "Madrid", "Madrid", "Madrid", "Madryt", "Мадрид", "Мадрыд"),
        new("ES", "Barcelona", "Barcelona", "Barcelone", "Barcelona", "Barcelona", "Барселона", "Барселона"),
        new("ES", "Valencia", "Valencia", "Valence", "Valencia", "Walencja", "Валенсія", "Валенсія"),
        new("ES", "Seville", "Sevilla", "Séville", "Sevilla", "Sewilla", "Севілья", "Севілья", ["Sevilla"]),
        new("ES", "Zaragoza", "Zaragoza", "Saragosse", "Saragossa", "Saragossa", "Сарагоса", "Сарагоса"),
        new("ES", "Málaga", "Málaga", "Malaga", "Málaga", "Malaga", "Малага", "Малага", ["Malaga"]),
        new("ES", "Murcia", "Murcia", "Murcie", "Murcia", "Murcja", "Мурсія", "Мурсія"),
        new("ES", "Palma", "Palma", "Palma", "Palma", "Palma", "Пальма", "Пальма", ["Palma de Mallorca"]),
        new("ES", "Las Palmas de Gran Canaria", "Las Palmas de Gran Canaria", "Las Palmas", "Las Palmas", "Las Palmas", "Лас-Пальмас", "Лас-Пальмас", ["Las Palmas"]),
        new("ES", "Bilbao", "Bilbao", "Bilbao", "Bilbao", "Bilbao", "Більбао", "Більбаа"),
        new("ES", "Alicante", "Alicante", "Alicante", "Alicante", "Alicante", "Аліканте", "Алікантэ"),
        new("ES", "Córdoba", "Córdoba", "Cordoue", "Córdoba", "Kordoba", "Кордова", "Кордава", ["Cordoba"]),
        new("ES", "Valladolid", "Valladolid", "Valladolid", "Valladolid", "Valladolid", "Вальядолід", "Вальядалід"),
        new("ES", "Vigo", "Vigo", "Vigo", "Vigo", "Vigo", "Віго", "Віга"),
        new("ES", "Gijón", "Gijón", "Gijón", "Gijón", "Gijón", "Хіхон", "Хіхон", ["Gijon"]),
        new("ES", "Granada", "Granada", "Grenade", "Granada", "Grenada", "Гранада", "Гранада"),

        // --- Latin America (ES) ---
        new("MX", "Mexico City", "Ciudad de México", "Mexico", "Mexiko-Stadt", "Meksyk", "Мехіко", "Мехіка", ["Ciudad de México"]),
        new("MX", "Guadalajara", "Guadalajara", "Guadalajara", "Guadalajara", "Guadalajara", "Гвадалахара", "Гвадалахара"),
        new("MX", "Monterrey", "Monterrey", "Monterrey", "Monterrey", "Monterrey", "Монтеррей", "Мантэрэй"),
        new("MX", "Puebla", "Puebla", "Puebla", "Puebla", "Puebla", "Пуебла", "Пуэбла"),
        new("MX", "Tijuana", "Tijuana", "Tijuana", "Tijuana", "Tijuana", "Тіхуана", "Ціхуана"),
        new("MX", "León", "León", "León", "León", "León", "Леон", "Леон", ["Leon"]),
        new("MX", "Ciudad Juárez", "Ciudad Juárez", "Ciudad Juárez", "Ciudad Juárez", "Ciudad Juárez", "Сьюдад-Хуарес", "Сьюдад-Хуарэс", ["Juarez"]),
        new("MX", "Cancún", "Cancún", "Cancún", "Cancún", "Cancún", "Канкун", "Канкун", ["Cancun"]),
        new("MX", "Mérida", "Mérida", "Mérida", "Mérida", "Mérida", "Мерида", "Мерыда", ["Merida"]),
        new("AR", "Buenos Aires", "Buenos Aires", "Buenos Aires", "Buenos Aires", "Buenos Aires", "Буенос-Айрес", "Буэнас-Айрэс"),
        new("AR", "Córdoba", "Córdoba", "Córdoba", "Córdoba", "Córdoba", "Кордова", "Кордава", ["Cordoba"]),
        new("AR", "Rosario", "Rosario", "Rosario", "Rosario", "Rosario", "Росаріо", "Расарыа"),
        new("AR", "Mendoza", "Mendoza", "Mendoza", "Mendoza", "Mendoza", "Мендоса", "Мендоса"),
        new("CO", "Bogotá", "Bogotá", "Bogota", "Bogotá", "Bogota", "Богота", "Багата", ["Bogota"]),
        new("CO", "Medellín", "Medellín", "Medellín", "Medellín", "Medellín", "Медельїн", "Медэльін", ["Medellin"]),
        new("CO", "Cali", "Cali", "Cali", "Cali", "Cali", "Калі", "Калі"),
        new("CO", "Barranquilla", "Barranquilla", "Barranquilla", "Barranquilla", "Barranquilla", "Барранкілья", "Баранкілья"),
        new("CO", "Cartagena", "Cartagena", "Carthagène", "Cartagena", "Cartagena", "Картахена", "Картахена"),
        new("PE", "Lima", "Lima", "Lima", "Lima", "Lima", "Ліма", "Ліма"),
        new("PE", "Arequipa", "Arequipa", "Arequipa", "Arequipa", "Arequipa", "Арекіпа", "Арэкіпа"),
        new("CL", "Santiago", "Santiago", "Santiago", "Santiago de Chile", "Santiago", "Сантьяго", "Сант'яга"),
        new("CL", "Valparaíso", "Valparaíso", "Valparaíso", "Valparaíso", "Valparaíso", "Вальпараїсо", "Вальпараіса", ["Valparaiso"]),
        new("VE", "Caracas", "Caracas", "Caracas", "Caracas", "Caracas", "Каракас", "Каракас"),
        new("VE", "Maracaibo", "Maracaibo", "Maracaibo", "Maracaibo", "Maracaibo", "Маракайбо", "Маракайба"),
        new("EC", "Quito", "Quito", "Quito", "Quito", "Quito", "Кіто", "Кіта"),
        new("EC", "Guayaquil", "Guayaquil", "Guayaquil", "Guayaquil", "Guayaquil", "Гуаякіль", "Гуаякіль"),
        new("UY", "Montevideo", "Montevideo", "Montevideo", "Montevideo", "Montevideo", "Монтевідео", "Мантэвідэа"),
        new("CU", "Havana", "La Habana", "La Havane", "Havanna", "Hawana", "Гавана", "Гавана", ["La Habana"]),
        new("DO", "Santo Domingo", "Santo Domingo", "Saint-Domingue", "Santo Domingo", "Santo Domingo", "Санто-Домінго", "Санта-Дамінга"),

        // --- France, Belgium, Switzerland, Luxembourg (FR / DE) ---
        new("FR", "Paris", "París", "Paris", "Paris", "Paryż", "Париж", "Парыж"),
        new("FR", "Marseille", "Marsella", "Marseille", "Marseille", "Marsylia", "Марсель", "Марсель"),
        new("FR", "Lyon", "Lyon", "Lyon", "Lyon", "Lyon", "Ліон", "Ліён"),
        new("FR", "Toulouse", "Toulouse", "Toulouse", "Toulouse", "Tuluza", "Тулуза", "Тулуза"),
        new("FR", "Nice", "Niza", "Nice", "Nizza", "Nicea", "Ніцца", "Ніца"),
        new("FR", "Nantes", "Nantes", "Nantes", "Nantes", "Nantes", "Нант", "Нант"),
        new("FR", "Strasbourg", "Estrasburgo", "Strasbourg", "Straßburg", "Strasburg", "Страсбург", "Страсбург"),
        new("FR", "Montpellier", "Montpellier", "Montpellier", "Montpellier", "Montpellier", "Монпельє", "Манпелье"),
        new("FR", "Bordeaux", "Burdeos", "Bordeaux", "Bordeaux", "Bordeaux", "Бордо", "Бардо"),
        new("FR", "Lille", "Lille", "Lille", "Lille", "Lille", "Лілль", "Ліль"),
        new("FR", "Rennes", "Rennes", "Rennes", "Rennes", "Rennes", "Ренн", "Рэн"),
        new("FR", "Reims", "Reims", "Reims", "Reims", "Reims", "Реймс", "Рэймс"),
        new("FR", "Toulon", "Tolón", "Toulon", "Toulon", "Tulon", "Тулон", "Тулон"),
        new("FR", "Grenoble", "Grenoble", "Grenoble", "Grenoble", "Grenoble", "Гренобль", "Грэнобль"),
        new("FR", "Dijon", "Dijon", "Dijon", "Dijon", "Dijon", "Діжон", "Дыжон"),
        new("FR", "Le Havre", "El Havre", "Le Havre", "Le Havre", "Hawr", "Гавр", "Гаўр"),
        new("FR", "Brest", "Brest", "Brest", "Brest", "Brest", "Брест", "Брэст"),
        new("BE", "Brussels", "Bruselas", "Bruxelles", "Brüssel", "Bruksela", "Брюссель", "Брусель", ["Bruxelles", "Brussel"]),
        new("BE", "Antwerp", "Amberes", "Anvers", "Antwerpen", "Antwerpia", "Антверпен", "Антверпен", ["Antwerpen"]),
        new("BE", "Ghent", "Gante", "Gand", "Gent", "Gandawa", "Гент", "Гент", ["Gent"]),
        new("BE", "Charleroi", "Charleroi", "Charleroi", "Charleroi", "Charleroi", "Шарлеруа", "Шарлеруа"),
        new("BE", "Liège", "Lieja", "Liège", "Lüttich", "Liège", "Льєж", "Льеж", ["Liege"]),
        new("BE", "Bruges", "Brujas", "Bruges", "Brügge", "Brugia", "Брюгге", "Бругэ", ["Brugge"]),
        new("CH", "Zurich", "Zúrich", "Zurich", "Zürich", "Zurych", "Цюрих", "Цюрых", ["Zürich"]),
        new("CH", "Geneva", "Ginebra", "Genève", "Genf", "Genewa", "Женева", "Жэнева", ["Genève"]),
        new("CH", "Basel", "Basilea", "Bâle", "Basel", "Bazylea", "Базель", "Базель"),
        new("CH", "Lausanne", "Lausana", "Lausanne", "Lausanne", "Lozanna", "Лозанна", "Лазана"),
        new("CH", "Bern", "Berna", "Berne", "Bern", "Berno", "Берн", "Берн"),
        new("CH", "Lucerne", "Lucerna", "Lucerne", "Luzern", "Lucerna", "Люцерн", "Люцэрн", ["Luzern"]),
        new("LU", "Luxembourg", "Luxemburgo", "Luxembourg", "Luxemburg", "Luksemburg", "Люксембург", "Люксембург", ["Luxembourg City"]),

        // --- Germany & Austria (DE) ---
        new("DE", "Berlin", "Berlín", "Berlin", "Berlin", "Berlin", "Берлін", "Берлін"),
        new("DE", "Hamburg", "Hamburgo", "Hambourg", "Hamburg", "Hamburg", "Гамбург", "Гамбург"),
        new("DE", "Munich", "Múnich", "Munich", "München", "Monachium", "Мюнхен", "Мюнхен", ["München"]),
        new("DE", "Cologne", "Colonia", "Cologne", "Köln", "Kolonia", "Кельн", "Кёльн", ["Köln"]),
        new("DE", "Frankfurt am Main", "Fráncfort", "Francfort", "Frankfurt am Main", "Frankfurt nad Menem", "Франкфурт-на-Майні", "Франкфурт-на-Майне", ["Frankfurt"]),
        new("DE", "Stuttgart", "Stuttgart", "Stuttgart", "Stuttgart", "Stuttgart", "Штутгарт", "Штутгарт"),
        new("DE", "Düsseldorf", "Düsseldorf", "Düsseldorf", "Düsseldorf", "Düsseldorf", "Дюссельдорф", "Дзюсельдорф", ["Dusseldorf"]),
        new("DE", "Leipzig", "Leipzig", "Leipzig", "Leipzig", "Lipsk", "Лейпциг", "Лейпцыг"),
        new("DE", "Dortmund", "Dortmund", "Dortmund", "Dortmund", "Dortmund", "Дортмунд", "Дортмунд"),
        new("DE", "Essen", "Essen", "Essen", "Essen", "Essen", "Ессен", "Эсэн"),
        new("DE", "Bremen", "Bremen", "Brême", "Bremen", "Brema", "Бремен", "Брэмен"),
        new("DE", "Dresden", "Dresde", "Dresde", "Dresden", "Drezno", "Дрезден", "Дрэздэн"),
        new("DE", "Hanover", "Hanóver", "Hanovre", "Hannover", "Hanower", "Ганновер", "Гановер", ["Hannover"]),
        new("DE", "Nuremberg", "Núremberg", "Nuremberg", "Nürnberg", "Norymberga", "Нюрнберг", "Нюрнберг", ["Nürnberg"]),
        new("DE", "Duisburg", "Duisburgo", "Duisbourg", "Duisburg", "Duisburg", "Дуйсбург", "Дуйсбург"),
        new("DE", "Bochum", "Bochum", "Bochum", "Bochum", "Bochum", "Бохум", "Бохум"),
        new("DE", "Wuppertal", "Wuppertal", "Wuppertal", "Wuppertal", "Wuppertal", "Вупперталь", "Вуперталь"),
        new("DE", "Bielefeld", "Bielefeld", "Bielefeld", "Bielefeld", "Bielefeld", "Білефельд", "Білефельд"),
        new("DE", "Bonn", "Bonn", "Bonn", "Bonn", "Bonn", "Бонн", "Бон"),
        new("DE", "Münster", "Münster", "Münster", "Münster", "Münster", "Мюнстер", "Мюнстэр", ["Munster"]),
        new("DE", "Karlsruhe", "Karlsruhe", "Karlsruhe", "Karlsruhe", "Karlsruhe", "Карлсруе", "Карлсруэ"),
        new("DE", "Mannheim", "Mannheim", "Mannheim", "Mannheim", "Mannheim", "Мангайм", "Мангейм"),
        new("DE", "Augsburg", "Augsburgo", "Augsbourg", "Augsburg", "Augsburg", "Аугсбург", "Аўгсбург"),
        new("DE", "Wiesbaden", "Wiesbaden", "Wiesbaden", "Wiesbaden", "Wiesbaden", "Вісбаден", "Вісбадэн"),
        new("DE", "Aachen", "Aquisgrán", "Aix-la-Chapelle", "Aachen", "Akwizgran", "Аахен", "Ахен"),
        new("DE", "Freiburg", "Friburgo", "Fribourg-en-Brisgau", "Freiburg im Breisgau", "Fryburg Bryzgowijski", "Фрайбург", "Фрайбург", ["Freiburg im Breisgau"]),
        new("DE", "Mainz", "Maguncia", "Mayence", "Mainz", "Moguncja", "Майнц", "Майнц"),
        new("DE", "Lübeck", "Lübeck", "Lübeck", "Lübeck", "Lubeka", "Любек", "Любек", ["Lubeck"]),
        new("DE", "Rostock", "Rostock", "Rostock", "Rostock", "Rostock", "Росток", "Ростак"),
        new("DE", "Potsdam", "Potsdam", "Potsdam", "Potsdam", "Poczdam", "Потсдам", "Патсдам"),
        new("AT", "Vienna", "Viena", "Vienne", "Wien", "Wiedeń", "Відень", "Вена", ["Wien"]),
        new("AT", "Graz", "Graz", "Graz", "Graz", "Graz", "Грац", "Грац"),
        new("AT", "Linz", "Linz", "Linz", "Linz", "Linz", "Лінц", "Лінц"),
        new("AT", "Salzburg", "Salzburgo", "Salzbourg", "Salzburg", "Salzburg", "Зальцбург", "Зальцбург"),
        new("AT", "Innsbruck", "Innsbruck", "Innsbruck", "Innsbruck", "Innsbruck", "Інсбрук", "Інсбрук"),
        new("AT", "Klagenfurt", "Klagenfurt", "Klagenfurt", "Klagenfurt", "Klagenfurt", "Клагенфурт", "Клагенфурт"),

        // --- Poland (PL) ---
        new("PL", "Warsaw", "Varsovia", "Varsovie", "Warschau", "Warszawa", "Варшава", "Варшава", ["Warszawa"]),
        new("PL", "Kraków", "Cracovia", "Cracovie", "Krakau", "Kraków", "Краків", "Кракаў", ["Krakow"]),
        new("PL", "Łódź", "Łódź", "Łódź", "Łódź", "Łódź", "Лодзь", "Лодзь", ["Lodz"]),
        new("PL", "Wrocław", "Breslavia", "Wrocław", "Breslau", "Wrocław", "Вроцлав", "Уроцлаў", ["Wroclaw"]),
        new("PL", "Poznań", "Poznan", "Poznań", "Posen", "Poznań", "Познань", "Познань", ["Poznan"]),
        new("PL", "Gdańsk", "Gdansk", "Gdańsk", "Danzig", "Gdańsk", "Гданськ", "Гданьск", ["Gdansk"]),
        new("PL", "Szczecin", "Szczecin", "Szczecin", "Stettin", "Szczecin", "Щецин", "Шчэцін"),
        new("PL", "Bydgoszcz", "Bydgoszcz", "Bydgoszcz", "Bromberg", "Bydgoszcz", "Бидгощ", "Быдгашч"),
        new("PL", "Lublin", "Lublin", "Lublin", "Lublin", "Lublin", "Люблін", "Люблін"),
        new("PL", "Białystok", "Białystok", "Białystok", "Białystok", "Białystok", "Білосток", "Беласток", ["Bialystok"]),
        new("PL", "Katowice", "Katowice", "Katowice", "Kattowitz", "Katowice", "Катовіце", "Катавіцы"),
        new("PL", "Gdynia", "Gdynia", "Gdynia", "Gdingen", "Gdynia", "Гдиня", "Гдыня"),
        new("PL", "Częstochowa", "Częstochowa", "Częstochowa", "Tschenstochau", "Częstochowa", "Ченстохова", "Чэнстахова", ["Czestochowa"]),
        new("PL", "Radom", "Radom", "Radom", "Radom", "Radom", "Радом", "Радам"),
        new("PL", "Toruń", "Toruń", "Toruń", "Thorn", "Toruń", "Торунь", "Торунь", ["Torun"]),
        new("PL", "Rzeszów", "Rzeszów", "Rzeszów", "Rzeszów", "Rzeszów", "Ряшів", "Жэшаў", ["Rzeszow"]),
        new("PL", "Kielce", "Kielce", "Kielce", "Kielce", "Kielce", "Кельце", "Кельцы"),
        new("PL", "Olsztyn", "Olsztyn", "Olsztyn", "Allenstein", "Olsztyn", "Ольштин", "Ольштын"),
        new("PL", "Gliwice", "Gliwice", "Gliwice", "Gleiwitz", "Gliwice", "Глівіце", "Глівіцы"),
        new("PL", "Zabrze", "Zabrze", "Zabrze", "Hindenburg", "Zabrze", "Забже", "Забжэ"),

        // --- Ukraine (UK) ---
        new("UA", "Kyiv", "Kiev", "Kiev", "Kiew", "Kijów", "Київ", "Кіеў", ["Kiev"]),
        new("UA", "Kharkiv", "Járkov", "Kharkiv", "Charkiw", "Charków", "Харків", "Харкаў", ["Kharkov"]),
        new("UA", "Odesa", "Odesa", "Odessa", "Odessa", "Odessa", "Одеса", "Адэса", ["Odessa"]),
        new("UA", "Dnipro", "Dnipró", "Dnipro", "Dnipro", "Dniepr", "Дніпро", "Дняпро", ["Dnipropetrovsk"]),
        new("UA", "Donetsk", "Donetsk", "Donetsk", "Donezk", "Donieck", "Донецьк", "Данецк"),
        new("UA", "Zaporizhzhia", "Zaporiyia", "Zaporijjia", "Saporischschja", "Zaporoże", "Запоріжжя", "Запарожжа", ["Zaporizhia"]),
        new("UA", "Lviv", "Leópolis", "Lviv", "Lwiw", "Lwów", "Львів", "Львоў", ["Lvov"]),
        new("UA", "Kryvyi Rih", "Krivói Rog", "Kryvyï Rih", "Krywyj Rih", "Krzywy Róg", "Кривий Ріг", "Крывы Рог"),
        new("UA", "Mykolaiv", "Mikolaiv", "Mykolaïv", "Mykolajiw", "Mikołajów", "Миколаїв", "Мікалаеў", ["Nikolaev"]),
        new("UA", "Mariupol", "Mariúpol", "Marioupol", "Mariupol", "Mariupol", "Маріуполь", "Марыупаль"),
        new("UA", "Luhansk", "Lugansk", "Louhansk", "Luhansk", "Ługańsk", "Луганськ", "Луганск"),
        new("UA", "Vinnytsia", "Vínnitsa", "Vinnytsia", "Winnyzja", "Winnica", "Вінниця", "Вінніца", ["Vinnitsa"]),
        new("UA", "Sevastopol", "Sebastopol", "Sébastopol", "Sewastopol", "Sewastopol", "Севастополь", "Севастопаль"),
        new("UA", "Simferopol", "Simferópol", "Simferopol", "Simferopol", "Symferopol", "Сімферополь", "Сімферопаль"),
        new("UA", "Kherson", "Jersón", "Kherson", "Cherson", "Chersoń", "Херсон", "Херсон"),
        new("UA", "Poltava", "Poltava", "Poltava", "Poltawa", "Połtawa", "Полтава", "Палтава"),
        new("UA", "Chernihiv", "Chernígov", "Tchernihiv", "Tschernihiw", "Czernihów", "Чернігів", "Чарнігаў", ["Chernigov"]),
        new("UA", "Cherkasy", "Cherkasy", "Tcherkassy", "Tscherkassy", "Czerkasy", "Черкаси", "Чаркасы"),
        new("UA", "Khmelnytskyi", "Jmelnitski", "Khmelnytskyï", "Chmelnyzkyj", "Chmielnicki", "Хмельницький", "Хмяльніцкі"),
        new("UA", "Chernivtsi", "Chernivtsí", "Tchernivtsi", "Czernowitz", "Czerniowce", "Чернівці", "Чарнаўцы"),
        new("UA", "Zhytomyr", "Zhitómir", "Jytomyr", "Schytomyr", "Żytomierz", "Житомир", "Жытомір"),
        new("UA", "Sumy", "Sumy", "Soumy", "Sumy", "Sumy", "Суми", "Сумы"),
        new("UA", "Rivne", "Rivne", "Rivne", "Riwne", "Równe", "Рівне", "Роўна"),
        new("UA", "Ivano-Frankivsk", "Ivano-Frankivsk", "Ivano-Frankivsk", "Iwano-Frankiwsk", "Iwano-Frankiwsk", "Івано-Франківськ", "Івана-Франкоўск"),
        new("UA", "Ternopil", "Ternópil", "Ternopil", "Ternopil", "Tarnopol", "Тернопіль", "Цярнопаль"),
        new("UA", "Lutsk", "Lutsk", "Loutsk", "Luzk", "Łuck", "Луцьк", "Луцк"),
        new("UA", "Uzhhorod", "Úzhgorod", "Oujhorod", "Uschhorod", "Użhorod", "Ужгород", "Ужгарад"),

        // --- Belarus (BE) ---
        new("BY", "Minsk", "Minsk", "Minsk", "Minsk", "Mińsk", "Мінськ", "Мінск"),
        new("BY", "Gomel", "Gómel", "Homiel", "Homel", "Homel", "Гомель", "Гомель", ["Homyel", "Homiel"]),
        new("BY", "Mogilev", "Maguilov", "Mahiliow", "Mahiljou", "Mohylew", "Могильов", "Магілёў", ["Mahilyow", "Mahiliou"]),
        new("BY", "Vitebsk", "Vítebsk", "Vitebsk", "Wizebsk", "Witebsk", "Вітебськ", "Віцебск", ["Vitsyebsk"]),
        new("BY", "Grodno", "Grodno", "Hrodna", "Hrodna", "Grodno", "Гродно", "Гродна", ["Hrodna"]),
        new("BY", "Brest", "Brest", "Brest", "Brest", "Brześć", "Брест", "Брэст"),
        new("BY", "Babruysk", "Babruisk", "Babrouïsk", "Babrujsk", "Bobrujsk", "Бобруйськ", "Бабруйск", ["Bobruisk"]),
        new("BY", "Baranavichy", "Baránavichi", "Baranavitchy", "Baranawitschy", "Baranowicze", "Барановичі", "Баранавічы", ["Baranovichi"]),
        new("BY", "Barysaw", "Barísov", "Baryssaw", "Baryssau", "Borysów", "Борисов", "Барысаў", ["Borisov"]),
        new("BY", "Pinsk", "Pinsk", "Pinsk", "Pinsk", "Pińsk", "Пінськ", "Пінск"),
        new("BY", "Orsha", "Orsha", "Orcha", "Orscha", "Orsza", "Орша", "Орша"),
        new("BY", "Mazyr", "Mazyr", "Mazyr", "Masyr", "Mozyrz", "Мозир", "Мазыр", ["Mozyr"]),
        new("BY", "Salihorsk", "Saligorsk", "Salihorsk", "Salihorsk", "Soligorsk", "Солігорськ", "Салігорск", ["Soligorsk"]),
        new("BY", "Navapolatsk", "Navapólatsk", "Navapolatsk", "Nawapolazk", "Nowopołock", "Новополоцьк", "Наваполацк", ["Novopolotsk"]),
        new("BY", "Lida", "Lida", "Lida", "Lida", "Lida", "Ліда", "Ліда"),
        new("BY", "Polotsk", "Pólatsk", "Polatsk", "Polazk", "Połock", "Полоцьк", "Полацк", ["Polatsk"])
    ];

    private static readonly Dictionary<string, CountryTranslation> CountriesByCode;
    private static readonly Dictionary<(string CountryCode, string NormalizedName), CityTranslation> CitiesByKey;
    private static readonly Dictionary<string, List<CityTranslation>> CitiesByAnyName;

    static CityLocalizer()
    {
        CountriesByCode = new Dictionary<string, CountryTranslation>(StringComparer.OrdinalIgnoreCase);
        foreach (var country in CountryEntries)
            CountriesByCode[country.Code] = country;

        CitiesByKey = new Dictionary<(string, string), CityTranslation>();
        CitiesByAnyName = new Dictionary<string, List<CityTranslation>>(StringComparer.Ordinal);
        foreach (var entry in CityEntries)
        {
            RegisterCityKey(entry.CountryCode, entry.CanonicalEn, entry);
            RegisterNameAlias(entry.CanonicalEn, entry);
            RegisterNameAlias(entry.Es, entry);
            RegisterNameAlias(entry.Fr, entry);
            RegisterNameAlias(entry.De, entry);
            RegisterNameAlias(entry.Pl, entry);
            RegisterNameAlias(entry.Uk, entry);
            RegisterNameAlias(entry.Be, entry);
            if (entry.Aliases is not null)
            {
                foreach (var alias in entry.Aliases)
                {
                    RegisterCityKey(entry.CountryCode, alias, entry);
                    RegisterNameAlias(alias, entry);
                }
            }
        }
    }

    public static int SupportedCityCount => CityEntries.Length;

    public static string LocalizeName(City city, string? language = null)
    {
        var lang = NormalizeLanguage(language);
        if (TryFindCity(city, out var entry))
            return SelectLanguage(entry, lang);
        return city.Name;
    }

    public static string LocalizeCountry(string countryCode, string fallback, string? language = null)
    {
        var lang = NormalizeLanguage(language);
        if (CountriesByCode.TryGetValue(countryCode, out var entry))
            return SelectCountryLanguage(entry, lang);
        return fallback;
    }

    public static string LocalizeLocation(City city, string? language = null)
    {
        var name = LocalizeName(city, language);
        var country = LocalizeCountry(city.CountryCode, city.Country, language);
        return string.IsNullOrWhiteSpace(city.Region) ||
               city.Region.Equals(city.Name, StringComparison.OrdinalIgnoreCase) ||
               city.Region.Equals(name, StringComparison.OrdinalIgnoreCase)
            ? $"{name}, {country}"
            : $"{name}, {city.Region}, {country}";
    }

    public static string LocalizeDisplay(City city, string? language = null) =>
        $"{LocalizeLocation(city, language)}  ·  {city.TimeZone}";

    public static bool MatchesQuery(City city, string cityPart, string? regionOrCountryPart, string countryCodeFilter)
    {
        if (!string.IsNullOrEmpty(countryCodeFilter) &&
            !city.CountryCode.StartsWith(countryCodeFilter, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.IsNullOrEmpty(cityPart))
        {
            var normalizedPart = Normalize(cityPart);
            var matched = Normalize(city.Name).StartsWith(normalizedPart, StringComparison.Ordinal);
            if (!matched && TryFindCity(city, out var entry))
            {
                matched = AllNames(entry).Any(n => Normalize(n).StartsWith(normalizedPart, StringComparison.Ordinal));
            }
            if (!matched) return false;
        }

        if (!string.IsNullOrEmpty(regionOrCountryPart))
        {
            var normalizedSecond = Normalize(regionOrCountryPart);
            var secondMatch =
                Normalize(city.Country).StartsWith(normalizedSecond, StringComparison.Ordinal) ||
                Normalize(city.CountryCode).StartsWith(normalizedSecond, StringComparison.Ordinal) ||
                Normalize(city.Region ?? "").StartsWith(normalizedSecond, StringComparison.Ordinal);
            if (!secondMatch && CountriesByCode.TryGetValue(city.CountryCode, out var countryEntry))
            {
                secondMatch = AllCountryNames(countryEntry)
                    .Any(n => Normalize(n).StartsWith(normalizedSecond, StringComparison.Ordinal));
            }
            if (!secondMatch) return false;
        }

        return true;
    }

    /// <summary>
    /// Resolves a local-language city query (e.g. "Варшава", "Мінск", "Monachium", "Londres")
    /// into its canonical English name so Open-Meteo geocoding finds the right city reliably.
    /// </summary>
    public static (string Query, string? CountryHint) ResolveSearchQuery(string query, string? countryCode = null)
    {
        var trimmed = query.Trim();
        if (trimmed.Length == 0) return (trimmed, countryCode);
        var normalized = Normalize(trimmed);

        if (CitiesByAnyName.TryGetValue(normalized, out var exactMatches))
        {
            var chosen = SelectMatch(exactMatches, countryCode);
            if (chosen is not null)
                return (chosen.CanonicalEn, string.IsNullOrEmpty(countryCode) && exactMatches.Count == 1 ? chosen.CountryCode : countryCode);
        }

        // Prefix match for partial non-ASCII/localized input (at least 3 chars) when unambiguous
        if (normalized.Length >= 3)
        {
            var prefixMatches = CityEntries
                .Where(e => string.IsNullOrEmpty(countryCode) || e.CountryCode.Equals(countryCode, StringComparison.OrdinalIgnoreCase))
                .Where(e => AllNames(e).Any(n => Normalize(n).StartsWith(normalized, StringComparison.Ordinal)))
                .ToList();
            if (prefixMatches.Count == 1)
                return (prefixMatches[0].CanonicalEn, string.IsNullOrEmpty(countryCode) ? prefixMatches[0].CountryCode : countryCode);
        }

        return (trimmed, countryCode);
    }

    private static CityTranslation? SelectMatch(List<CityTranslation> matches, string? countryCode)
    {
        if (!string.IsNullOrEmpty(countryCode))
        {
            var inCountry = matches.FirstOrDefault(m => m.CountryCode.Equals(countryCode, StringComparison.OrdinalIgnoreCase));
            if (inCountry is not null) return inCountry;
        }
        return matches.FirstOrDefault();
    }

    private static bool TryFindCity(City city, out CityTranslation entry)
    {
        var code = city.CountryCode.ToUpperInvariant();
        if (CitiesByKey.TryGetValue((code, Normalize(city.Name)), out entry!))
            return true;
        return false;
    }

    private static void RegisterCityKey(string countryCode, string name, CityTranslation entry)
    {
        var key = (countryCode.ToUpperInvariant(), Normalize(name));
        CitiesByKey.TryAdd(key, entry);
    }

    private static void RegisterNameAlias(string name, CityTranslation entry)
    {
        var normalized = Normalize(name);
        if (!CitiesByAnyName.TryGetValue(normalized, out var list))
        {
            list = [];
            CitiesByAnyName[normalized] = list;
        }
        if (!list.Contains(entry)) list.Add(entry);
    }

    private static IEnumerable<string> AllNames(CityTranslation entry)
    {
        yield return entry.CanonicalEn;
        yield return entry.Es;
        yield return entry.Fr;
        yield return entry.De;
        yield return entry.Pl;
        yield return entry.Uk;
        yield return entry.Be;
        if (entry.Aliases is not null)
        {
            foreach (var alias in entry.Aliases)
                yield return alias;
        }
    }

    private static IEnumerable<string> AllCountryNames(CountryTranslation entry)
    {
        yield return entry.En;
        yield return entry.Es;
        yield return entry.Fr;
        yield return entry.De;
        yield return entry.Pl;
        yield return entry.Uk;
        yield return entry.Be;
    }

    private static string NormalizeLanguage(string? language)
    {
        var raw = string.IsNullOrWhiteSpace(language) ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName : language;
        return raw.Split('-', '_')[0].ToLowerInvariant();
    }

    private static string SelectLanguage(CityTranslation entry, string lang) => lang switch
    {
        "es" => entry.Es,
        "fr" => entry.Fr,
        "de" => entry.De,
        "pl" => entry.Pl,
        "uk" => entry.Uk,
        "be" => entry.Be,
        _ => entry.CanonicalEn
    };

    private static string SelectCountryLanguage(CountryTranslation entry, string lang) => lang switch
    {
        "es" => entry.Es,
        "fr" => entry.Fr,
        "de" => entry.De,
        "pl" => entry.Pl,
        "uk" => entry.Uk,
        "be" => entry.Be,
        _ => entry.En
    };

    private static string Normalize(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var decomposed = value.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            var lower = char.ToLowerInvariant(ch);
            if (lower == 'ł') sb.Append('l');
            else if (lower == 'ß') sb.Append("ss");
            else sb.Append(lower);
        }
        return sb.ToString();
    }
}
