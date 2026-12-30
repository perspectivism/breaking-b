using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace BreakingB.Catalog;

/// <summary>
/// The everyday names and abbreviations of CMS's groups of services (SRCH-01, ADR 0073): "office visit" is CMS's
/// "Office E&amp;M - New" and "Office E&amp;M - Established". Names only: which codes a group has is CMS's to say, in its
/// Restructured BETOS Classification System. A search that is no everyday name is matched with the groups' own names.
/// </summary>
internal static partial class ServiceGroups
{
    /// <summary>The dataset that gives the groups.</summary>
    internal const string Dataset = "service-groups";

    private const string OfficeNew = "Office E&M - New", OfficeEstablished = "Office E&M - Established", Emergency = "Emergency Department E&M",
        HospitalInitial = "Hospital E&M - Initial", HospitalSubsequent = "Hospital E&M - Subsequent", Critical = "Critical Care E&M",
        Nursing = "SNF E&M", Home = "Home E&M", CareManagement = "Transitional Care Management";

    private static readonly string[] Vaccines = ["Vaccine Administration", "Vaccine Product"];

    private const string Destruction = "Destruction by Neurolytic Agent - Back", Blocks = "Nerve Block Injection - Back", Fusions = "Arthrodesis - Spine", Chemistry = "Clinical Chemistry",
        Imaging = "Ultrasound - Abdomen and Pelvis", Joints = "Joint Injection", Muscles = "Musculoskeletal", Organs = "Other Organ Systems",
        LongTermCare = "Chronic, Principal, and Transitional Care Management";

    // The descriptions of a joint injection name the joint's size only in full: the short ones are alike for all of them.
    private const string MajorJoint = "major joint|^drain/inj joint/bursa";

    private static readonly string[] Ablations = ["nerve ablation", "radiofrequency", "radiofrequency ablation", "rf ablation", "rfa"];

    private static readonly string[] Epidurals = ["epidural injection", "epidural steroid injection", "esi"];

    private static readonly string[] FacetBlocks = ["facet block", "facet injection", "facet joint injection", "mbb", "medial branch block"];

    // How descriptions write an epidural injection, a facet joint, a fusion and the parts of the spine, abbreviated or in full.
    private const string Epidural = @"(?=.*\m(epidural|interlaminar|tfrm epi))", Facet = @"(?=.*\m(f jnt|facet|paravertebral))", Fused = "(?=.*arthr)";

    private static readonly (string[] Names, string About)[] Regions =
    [
        (["cervical", "cervical spine", "neck"], @"(?=.*\m(c/t|cerv|crv))"),
        (["low back", "lumbar", "lumbar spine", "lumbosacral"], @"(?=.*\m(l/s|lmbr|lum))"),
        (["thoracic", "thoracic spine"], @"(?=.*\m(c/t|thor|thrc))"),
    ];

    // Procedures on the spine: CMS's groups hold every part of it, and its short descriptions abbreviate the part ("cerv",
    // "l/s"), so the words themselves would not find them.
    private static readonly (string[] Names, string[] Groups, string About)[] Spine =
    [
        (Epidurals, [Blocks], "^" + Epidural),
        (FacetBlocks, [Blocks], "^" + Facet),
        .. Regions.SelectMany(r => new (string[], string[], string)[]
        {
            ([.. Named(r.Names, Ablations), .. Named([.. r.Names.SelectMany(n => new[] { n + " facet", n + " medial branch" })], Ablations)], [Destruction], "^" + r.About),
            (Named(r.Names, [.. Epidurals, "epidural"]), [Blocks], "^" + Epidural + r.About),
            (Named(r.Names, FacetBlocks), [Blocks], "^" + Facet + r.About),
            (Named(r.Names, ["fusion", "spinal fusion"]), [Fusions], "^" + Fused + r.About),
        }),
    ];

    // Pictures of the spine, whose short descriptions say "neck spine" and "chest spine". "Neck mri" is of its soft tissue.
    private static readonly (string[] Names, string[] Groups, string About)[] SpineImages =
    [
        .. new (string[] Names, string About)[]
        {
            (["cervical", "cervical spine", "c spine", "neck spine"], @"neck spine|\mcervical"),
            (["low back", "lumbar", "lumbar spine", "lumbosacral spine", "l spine"], @"lumbar|l-?s spine|lower spine|lumbosacral"),
            (["thoracic", "thoracic spine", "t spine"], "chest spine|thoracic|thorac spine"),
        }.SelectMany(r => new (string[], string[], string)[]
        {
            (Named(r.Names, ["ct"]), ["CT/CTA - Spine"], r.About),
            (Named(r.Names, ["mri"]), ["MRI/MRA - Spine"], r.About),
            (Named(r.Names, ["x-ray", "xray"]), ["X-ray - Spine and Pelvis"], r.About),
        }),
    ];

    // Each list of names, with the groups they mean, the likeliest first. A group is found by any part of its name, so the
    // last entry of the first list is every other evaluation and management group.
    private static readonly (string[] Names, string[] Groups)[] Everyday =
    [
        (["evaluation management", "e/m", "e/m visit", "visit"], [OfficeNew, OfficeEstablished, Emergency, HospitalInitial, HospitalSubsequent, Critical, Nursing, Home, "E&M"]),
        (["clinic visit", "doctor visit", "office e/m", "office outpatient visit", "office visit", "outpatient visit", "physician visit"], [OfficeNew, OfficeEstablished]),
        (["new patient", "new patient e/m", "new patient office visit", "new patient visit"], [OfficeNew]),
        (["established patient", "established patient e/m", "established patient office visit", "established patient visit", "follow up visit"], [OfficeEstablished]),
        (["ed visit", "emergency department visit", "emergency room", "emergency room visit", "emergency visit", "er", "er visit"], [Emergency]),
        (["hospital e/m", "hospital visit", "inpatient visit"], [HospitalInitial, HospitalSubsequent]),
        (["critical care visit"], [Critical]),
        (["nursing facility visit", "nursing home", "nursing home visit", "snf visit"], [Nursing]),
        (["home e/m", "home visit", "house call"], [Home]),
        (["annual wellness exam", "awv", "wellness visit"], ["Annual Wellness Visits"]),
        (["phone call", "phone visit", "telephone call", "telephone visit"], ["Telephone Services"]),
        (["eye exam"], ["Ophthalmological E&M"]),
        ([.. Named(["", "back", "facet", "medial branch", "spinal", "spine"], Ablations), "facet ablation", "facet denervation", "medial branch ablation", "medial branch neurotomy"], [Destruction]),
        (["back brace"], ["Lumbar Sacral Orthosis"]),
        (["blood draw"], ["Venipuncture"]),
        (["carotid doppler", "carotid duplex", "carotid ultrasound"], ["Duplex Scan - Extracranial Arteries"]),
        (["cbc", "complete blood count"], ["Blood Count"]),
        (["chiropractic adjustment", "chiropractic manipulation", "chiropractic visit"], ["Chiropractic"]),
        (["arthrocentesis", "cortisone injection", "cortisone shot", "joint injection", "steroid injection", "steroid shot"], [Joints]),
        (["dvt ultrasound", "venous doppler", "venous duplex"], ["Duplex Scan - Extremity Veins"]),
        (["ecg", "ekg"], ["Electrocardiogram"]),
        (["echo", "echocardiogram"], ["Echocardiography"]),
        (["egd", "upper endoscopy", "upper gi endoscopy"], ["Upper GI Endoscopy"]),
        (["hip replacement", "tha", "total hip replacement"], ["Arthroplasty - Hip"]),
        (["discharge day", "discharge day management", "hospital discharge"], ["Hospital Discharge Management"]),
        (["hospital admission", "inpatient admission"], [HospitalInitial]),
        (["knee brace"], ["Knee Orthosis"]),
        (["knee replacement", "tka", "total knee replacement"], ["Arthroplasty - Knee"]),
        (["mammogram"], ["Mammography"]),
        (["kidney stone removal", "lithotripsy"], ["Calculus Removal - Urinary"]),
        (["laceration repair", "stitche", "suture", "wound repair"], ["Wound Repair - All Levels"]),
        (["nuclear stress test"], ["Myocardial Perfusion Scan"]),
        (["occupational therapy evaluation", "ot evaluation", "physical therapy evaluation", "pt evaluation"], ["PT/OT Evaluation"]),
        (["pet scan"], ["PET- Oncology", "Myocardial Perfusion Scan"]),
        (["pft", "pulmonary function test"], ["Pulmonary Function Testing"]),
        (["skin biopsy"], ["Skin Biopsy"]),
        (["breast biopsy"], ["Breast Biopsy"]),
        (["varicose vein ablation", "varicose vein treatment", "vein ablation"], ["Varicose Vein Ablation"]),
    ];

    // The usual service of a group that also holds rarer ones with lower codes, by its description: it is listed first.
    private static readonly (string[] Names, Regex About)[] First =
    [
        (["cbc", "complete blood count"], Usual("complete")),
        (["colonoscopy"], Usual("diagnostic")),
        (["ct abdomen pelvis"], Usual("ct abd ?&|computed tomography, abdomen and pelvis")),
        (["ecg", "ekg"], Usual("electrocardiogram (complete|tracing|report)|electrocardiogram, routine")),
        (["echo", "echocardiogram"], Usual("tte|transthoracic")),
        (["egd", "upper endoscopy", "upper gi endoscopy"], Usual("egd (diagnostic|biopsy)|esophagogastroduodenoscopy, flexible, transoral; (diagnostic|with biopsy)")),
        (["hip replacement", "knee replacement", "tha", "tka", "total hip replacement", "total knee replacement"], Usual("total (hip|knee)|knee, condyle and plateau; medial and lateral")),
        (["mammogram"], Usual("mammo ")),
        (["screening colonoscopy"], Usual("cancer screening")),
        (["varicose vein ablation", "vein ablation"], Usual("endoven")),
    ];

    // CMS has one group for giving every vaccine and one for the vaccines, so a shot is their codes whose description also
    // names the disease, or the vaccine by the abbreviation short descriptions use. A PostgreSQL regular expression.
    private static readonly (string[] Names, string About)[] Shots =
    [
        (["covid shot", "covid vaccine", "covid-19 shot", "covid-19 vaccine"], @"\m(covid|sars-?cov)"),
        (["flu", "flu shot", "flu vaccine", "influenza shot", "influenza vaccine"], @"\m(influenza|flu\M|(a|cc)?iiv|laiv|riv)"),
        (["hep b shot", "hep b vaccine", "hepatitis b shot", "hepatitis b vaccine"], @"\mhep(atitis)? ?b"),
        (["hep a shot", "hep a vaccine", "hepatitis a shot", "hepatitis a vaccine"], @"\mhep(atitis)? ?a\M"),
        (["hpv shot", "hpv vaccine"], "hpv|papilloma"),
        (["measles vaccine", "mmr", "mmr shot", "mmr vaccine"], @"\m(mmr|measles)"),
        (["meningitis shot", "meningitis vaccine", "meningococcal vaccine"], @"\mmen(b|a?cwy|ing)"),
        (["pneumococcal shot", "pneumococcal vaccine", "pneumonia shot", "pneumonia vaccine"], @"\m(pneumo|pcv|ppsv)"),
        (["rsv shot", "rsv vaccine"], @"\m(rsv\M|respiratory syncytial)"),
        (["shingle shot", "shingle vaccine", "shingrix", "zoster vaccine"], @"\m(hzv|zoster)"),
        (["td shot", "td vaccine", "tetanus shot", "tetanus vaccine"], @"\m(tdap|td|tetanus)\M"),
        (["tdap", "tdap shot", "tdap vaccine"], @"\mtdap\M"),
    ];

    // Other services and tests by the name or abbreviation an order uses, which CMS's descriptions write another way. The
    // sources of the names are in docs/adr/0073-medicare-service-groups.md.
    private static readonly (string[] Names, string[] Groups, string About)[] OtherNames =
    [
        (["acl reconstruction", "acl repair"], ["Arthroscopy - Lower Extremity", Muscles], "knee arthroscopy|knee ligament|cruciate"),
        (["acp", "advance care planning"], ["Care Management/Coordination"], "advncd care plan|advance care planning"),
        (["actinic keratosis"], ["Destruction Skin Lesion"], "premal"),
        (["afib ablation", "cardiac ablation", "heart ablation"], ["Comprehensive Electrophysiologic Evaluation"], "abltj|ablation|atrial fib"),
        (["abdomen ultrasound", "abdominal ultrasound"], [Imaging], "us exam abd|exam of abdomen|ultrasound, abdominal, real"),
        (["allergy injection", "allergy shot"], ["Injections and Infusions (nononcologic)", "Treatment - Miscellaneous"], "immunotherapy"),
        (["allergy skin test", "allergy test", "allergy testing"], ["Test - Miscellaneous", "Immunoassay"], "xtrcs|allergenic extract|allergen specific ige"),
        (["annual exam", "annual physical", "physical exam"], ["Annual Wellness Visits", "Office/Outpatient Services"], "wellness visit|initial preventive|prev visit|per pm|preventive medicine"),
        (["b12 injection", "b12 shot", "vitamin b12 injection"], ["Injections and Infusions (nononcologic)"], "cyanocobalamin"),
        (["b12 level", "b12 test", "vitamin b12", "vitamin b12 level", "vitamin b12 test"], [Chemistry], "cyanocobalamin"),
        (["bmp"], [Chemistry], @"\m(basic metabolic|metabolc)"),
        (["bnp"], [Chemistry], "natriuretic"),
        (["botox", "botox injection"], ["Musculoskeletal"], "chemodener"),
        (["cmp"], [Chemistry], "comprehen[a-z]* metabolic"),
        (["brain ct", "ct head"], ["CT/CTA - Head and Neck"], "head/brain|head or brain"),
        (["bunion removal", "bunion surgery", "bunionectomy"], [Muscles], "hlx vlgs|hallux valgus|bunion"),
        (["bypass surgery", "cabg", "coronary bypass", "heart bypass"], ["Cardiovascular"], "cabg|coronary artery bypass"),
        (["c section", "cesarean", "cesarean section"], [Organs], "cesarean delivery"),
        (["callus removal", "corn removal"], ["Removal or Shaving of Skin Growth"], "hyprker|hyperkeratotic"),
        (["cardiac cath", "cardiac catheterization", "heart cath", "heart catheterization"], ["Percutaneous Transcatheterization"], @"(hrt|heart) cath|(hrt|coronary) (art|artery|art/grft)\M.*angio|catheter placement in coronary"),
        (["cataract removal", "cataract surgery"], ["Cataract Surgery"], "ctrc rmvl|cataract surg|cataract removal"),
        (["ccm", "chronic care management"], [LongTermCare], "chrnc care|chronic care"),
        (["central line", "central line placement"], ["Venous Catheter Insertion"], "cv cath|centrally inserted"),
        (["colonoscopy polyp removal", "colonoscopy polypectomy", "colonoscopy snare"], ["Colonoscopy - Lesion Removal"], "colonoscopy"),
        (["colonoscopy"], ["Lower GI Endoscopy - Other", "Colonoscopy - Lesion Removal"], "colonoscopy"),
        (["conscious sedation", "moderate sedation"], ["Anesthesia"], "mod sed|moderate sedation"),
        (["crp"], [Chemistry], "^c-reactive"),
        (["chest ct", "ct thorax"], ["CT/CTA - Chest"], "thorax"),
        (["chest cta"], ["CT/CTA - Chest"], "angio"),
        (["ct abdomen pelvis"], ["CT/CTA - Abdomen and Pelvis"], "abd & pel|abd&pl|abdomen and pelvis"),
        (["d c", "dilation curettage"], [Organs], "dilation and curettage"),
        (["dexa", "dexa scan", "dxa", "bone density scan", "bone density test"], ["Standard X-ray"], "dxa|dual-energy"),
        (["ct elbow", "ct hand", "ct shoulder", "ct wrist"], ["CT Scan"], "upp?e?r extremity"),
        (["ct ankle", "ct foot", "ct hip", "ct knee"], ["CT Scan"], "(lower|lwr) extremity"),
        (["diagnostic mammogram"], ["Mammography"], "dx mammo|diagnostic mammo"),
        (["discectomy", "diskectomy", "microdiscectomy"], ["Laminotomy or Laminectomy - Lumbar", Muscles], "lamot dcmprn|ndsc dcmprn|disk surgery|diskectomy|herniated intervertebral"),
        (["dry needling"], ["Electrical Nerve Conductivity"], "ndl insj w/o njx|needle insertion"),
        (["ear tube", "ear tube placement", "tympanostomy", "tympanostomy tube"], [Organs], "create eardrum opening|^tympanostomy"),
        (["esr", "sedimentation rate"], [Chemistry], @"\msed(imentation)? rate"),
        (["cerumen removal", "ear lavage", "ear wax removal", "earwax", "earwax removal"], [Organs], "impacted (ear wax|cerumen)"),
        (["feeding tube placement", "g tube placement", "peg placement", "peg tube", "peg tube placement"], ["Upper GI Endoscopy", "Digestive/Gastrointestinal"], "place gastrostomy|percutaneous gastrostomy|insertion of gastrostomy"),
        (["flu swab", "flu test", "influenza test"], ["Infectious Agent Detection", "Immunoassay"], "influenza"),
        (["hcg", "pregnancy test"], [Chemistry, "Urinalysis"], "chorionic gonadotropin (test|assay)|gonadotropin, chorionic|pregnancy test"),
        (["hernia repair"], ["Hernia Repair", "Digestive/Gastrointestinal"], @"\m(hernia|hern|hrn)\M"),
        (["incisional hernia repair", "umbilical hernia repair", "ventral hernia repair"], ["Digestive/Gastrointestinal"], "aa hrn|anterior abdominal hernia"),
        (["inguinal hernia repair"], ["Hernia Repair", "Digestive/Gastrointestinal"], @"\ming hern|i/hern|inguinal hernia"),
        (["holter", "holter monitor"], ["Electrocardiogram"], "xtrnl ecg rec *(up|<)|up to 48 hours"),
        (["hydration iv", "iv fluid"], ["Intravenous Infusion, Hydration"], "hydrat"),
        (["im injection", "injection administration", "intramuscular injection", "subcutaneous injection"], ["Injection Administration"], "inj sc/im|subcutaneous or intramuscular"),
        (["ingrown nail", "ingrown toenail"], ["Nail Procedure"], "avulsion|avlsn|matrix|wedge"),
        (["inr", "pt inr"], [Chemistry], "^prothrombin time"),
        (["iud", "iud insertion", "iud placement"], [Organs], "insert.*intrauterine"),
        (["iud removal"], [Organs], "remov.*intrauterine"),
        (["hip aspiration", "hip injection", "knee aspiration", "knee injection", "shoulder aspiration", "shoulder injection"], [Joints], MajorJoint),
        (["knee arthroscopy"], ["Arthroscopy - Lower Extremity"], "knee"),
        (["shoulder arthroscopy"], ["Arthroscopy - Upper Extremity"], @"\m(sho|shoulder)\M"),
        (["genicular nerve block", "genicular nerve injection"], [Joints], "gnclr|genicular"),
        (["greater occipital nerve block", "occipital nerve block", "occipital nerve injection"], [Muscles], "njx.*ocpl|injection.*occipital nerve"),
        (["sacroiliac injection", "sacroiliac joint injection", "si injection", "si joint injection"], [Joints, Blocks], "sacroiliac|si jt"),
        (["nerve block", "peripheral nerve block"], [Muscles, Blocks], @"njx aa&/strd|\mn block|injection.*anesthetic agent"),
        (["scs", "spinal cord stimulator"], ["Neurostimulator - Back"], "."),
        (["kidney ultrasound", "renal ultrasound"], [Imaging], "back wall|retroperiton|k transpl|transplanted kidney"),
        (["kyphoplasty"], ["Percutaneous Vertebroplasty"], "augmentation"),
        (["lft", "liver function", "liver function panel", "liver function test", "liver panel"], [Chemistry], "hepatic function"),
        (["lumbar puncture", "spinal tap"], [Muscles, "Neurologic"], "spi pnxr|spinal puncture"),
        (["lumpectomy"], ["Mastectomy"], "partial mastectomy"),
        (["mri ankle", "mri hip", "mri knee"], ["MRI/MRA - Lower Extremity"], @"\m(jnt|joint)"),
        (["mri elbow", "mri shoulder", "mri wrist"], ["MRI/MRA - Other"], "joint upr|joint of upper"),
        (["mole removal"], ["Skin Lesion Excision"], "b9|benign"),
        (["complete nail avulsion", "nail avulsion", "nail removal", "partial nail avulsion", "toenail avulsion", "toenail removal"], ["Nail Procedure"], "avulsion|avlsn"),
        (["debride nail", "debride toenail", "nail debridement", "nail trimming", "toenail debridement", "toenail trimming", "trim nail", "trim toenail"], ["Nail Procedure"], "trim|debride"),
        (["ncs", "ncv", "nerve conduction", "nerve conduction study"], ["Electrical Nerve Conductivity"], "nrv cndj|nerve conduction"),
        (["negative pressure wound therapy", "npwt", "wound vac"], ["Skin", "Other DME"], "neg prs wnd|negative pressure wound"),
        (["ob ultrasound", "obstetric ultrasound", "pregnancy ultrasound"], [Imaging], @"^ob us|\m(us obstetric|pregnant uterus)|^ob "),
        (["pacemaker implant", "pacemaker insertion", "pacemaker placement"], ["Pacemaker Insertion"], @"\m(ins|insert|insrt|insj|insertion)\M"),
        (["pelvic ultrasound"], [Imaging], "us exam pelvic|transvaginal us non|pelvic \\(nonobstetric|transvaginal"),
        (["picc", "picc line", "picc line placement", "picc placement"], ["Venous Catheter Insertion"], @"\mpicc\M|peripherally inserted"),
        (["prostate biopsy"], [Organs, "Surgical Pathology Examination"], @"\mbx prst8|biopsy, prostate|prostate needle biopsy"),
        (["psa", "psa test"], [Chemistry, "Immunoassay"], @"assay of psa|\mprostate specific antigen"),
        (["psg"], ["Sleep Study"], "polysom"),
        (["psych evaluation", "psychiatric evaluation"], ["Psychotherapy - Nongroup"], "psych(iatric)? diag"),
        (["ptt"], [Chemistry], "^thromboplastin time"),
        (["punch biopsy"], ["Skin Biopsy"], "punch"),
        (["screening colonoscopy"], ["Lower GI Endoscopy - Other"], "colonoscopy"),
        (["screening mammogram"], ["Mammography"], "scr mammo|screening mammo"),
        (["shave biopsy"], ["Skin Biopsy"], "tangntl|tangential"),
        (["skin tag", "skin tag removal"], ["Removal or Shaving of Skin Growth"], "skin tag"),
        (["quit smoking", "smoking cessation", "tobacco cessation"], ["Behavioral Health Services", "Psychotherapy"], "smoking"),
        (["cardiac stress test", "exercise stress test", "stress test", "treadmill test"], ["Electrocardiogram"], "cv stress|cardiovascular stress"),
        (["strep test"], ["Infectious Agent Detection", "Immunoassay"], "streptococcus, group a"),
        (["spinal fusion", "spine fusion"], [Fusions], "arthr"),
        (["stress echo", "stress echocardiogram"], ["Echocardiography"], "stress"),
        (["tavr", "transcatheter aortic valve replacement"], ["Percutaneous Transcatheterization"], "aortic valve perq|replace aortic valve open|trcath replace aortic|transcatheter aortic valve"),
        (["tcm", "transitional care", "transitional care management"], [LongTermCare], "transj care|transitional care"),
        (["thoracentesis"], [Organs], "aspirate pleura|^thoracentesis"),
        (["neck ultrasound", "thyroid ultrasound"], ["Ultrasound - Nonspecific"], "head and neck"),
        (["tomosynthesis", "3d mammogram"], ["Mammography"], "tomosynthesis"),
        (["tonsil removal", "tonsillectomy"], [Organs], "remov.*tonsils|^tonsillectomy"),
        (["trigger point injection"], [Muscles], "trigger point"),
        (["tsh"], [Chemistry], "thyroid stim.*hormone"),
        (["ua"], [Chemistry], "^urinalysis"),
        (["drug screen", "drug test", "uds", "urine drug screen"], ["Drug Tests"], "drug test.*(prsmv|presumptive)"),
        (["vaginal delivery"], [Organs], "obstetrical care|^vaginal delivery"),
        (["vasectomy"], [Organs], "removal of sperm duct|^vasectomy"),
        (["wart removal"], ["Destruction Skin Lesion"], "b9|benign"),
    ];

    // Names that mean something else beside other words: "tablet er" is extended release, and "liver rfa" no nerve.
    private static readonly string[] OnlyAlone = ["d c", "em", "er", "hcg", "nerve ablation", "radiofrequency", "radiofrequency ablation", "rf ablation", "rfa", "suture", "ua", "visit"];

    // Beside one of these, "flu" is the disease and not its vaccine.
    private static readonly string[] Tests = ["antigen", "pcr", "swab", "test", "testing"];

    private static readonly FrozenDictionary<string, (string[] Groups, string? About)> ByName =
        Everyday.SelectMany(e => e.Names.Select(n => (Key: Key(n), e.Groups, About: (string?)null)))
            .Concat(Shots.SelectMany(s => s.Names.Select(n => (Key: Key(n), Groups: Vaccines, About: (string?)s.About))))
            .Concat(Spine.Concat(SpineImages).Concat(OtherNames).SelectMany(s => s.Names.Select(n => (Key: Key(n), s.Groups, About: (string?)s.About))))
            .ToDictionary(e => e.Key, e => (e.Groups, e.About)) // a name listed twice is refused
            .ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, Regex> FirstByName =
        First.SelectMany(f => f.Names.Select(n => (Key: Key(n), f.About))).ToFrozenDictionary(f => f.Key, f => f.About, StringComparer.Ordinal);

    // The names with their words, for a search that says more than a name: the one with the most words is meant.
    private static readonly (string[] Words, string Key)[] Longer =
        [.. ByName.Keys.Except(OnlyAlone.Select(Key)).Select(k => (Words: k.Split(' '), Key: k)).OrderByDescending(n => n.Words.Length).ThenBy(n => n.Key, StringComparer.Ordinal)];

    private static string[] Named(string[] places, string[] services) => [.. places.SelectMany(p => services.Select(s => $"{p} {s}".Trim()))];

    /// <summary>The groups the search is an everyday name of, or holds one of, the likeliest first; none when it does not.</summary>
    internal static IReadOnlyList<string> Of(string q) => Name(q) is { } name ? ByName[name].Groups : [];

    /// <summary>What a description must say besides, when the everyday name is only part of its groups; null when it is all of them.</summary>
    internal static string? About(string q) => Name(q) is { } name ? ByName[name].About : null;

    /// <summary>What the description of the usual service of an everyday name says, which is listed first; null when they are alike.</summary>
    internal static string? UsualOf(string q) => Name(q) is { } name && FirstByName.GetValueOrDefault(name) is { } first ? first.ToString() : null;

    /// <summary>
    /// The words of the search beside the everyday name, as in "knee brace hinged", which narrow its groups to the
    /// descriptions that have them: a PostgreSQL text query, the last word, unless a number, taken as still being typed.
    /// Null when there are none.
    /// </summary>
    internal static string? Besides(string q) => Others(q) is { Count: > 0 } others ? string.Join(" & ", others) + (Typing(q) is null ? string.Empty : ":*") : null;

    /// <summary>The last of those words, unless a number, which may still be being typed; null when there is none.</summary>
    internal static string? Typing(string q) => Others(q) is [.., var last] && !last.All(char.IsAsciiDigit) ? last : null;

    /// <summary>The words before it, as a PostgreSQL text query; null when there are none.</summary>
    internal static string? Settled(string q) => Others(q) is { Count: > 1 } others ? string.Join(" & ", others[..^1]) : null;

    /// <summary>The words of the everyday name the search is or holds; none when it does not.</summary>
    internal static string[] NameWords(string q) => Name(q)?.Split(' ') ?? [];

    private static List<string> Others(string q)
    {
        if (Name(q)?.Split(' ') is not { } named)
        {
            return [];
        }

        // "flu sh" is on its way to the longer name "flu shot", so its last word narrows nothing.
        List<string> others = [.. Tokens(q).Where(t => !named.Contains(t))];
        return others is [var only] && Longer.Any(n => n.Words.Length == named.Length + 1 && named.All(n.Words.Contains) && n.Words.Except(named).Single().StartsWith(only, StringComparison.Ordinal))
            ? []
            : others;
    }

    // The everyday name the search is, or else the longest one it holds. A description pasted whole says its own name.
    private static string? Name(string q)
    {
        if (SearchService.Pasted(q))
        {
            return null;
        }

        var words = Tokens(q);
        var key = string.Join(' ', words.Order(StringComparer.Ordinal));
        return ByName.ContainsKey(key) ? key : Longer.FirstOrDefault(n => n.Words.All(words.Contains) && !(n.Key == "flu" && words.Any(Tests.Contains))).Key;
    }

    /// <summary>Whether the search asks for this group by an everyday name: such a match leads, as only the code itself does.</summary>
    internal static bool Leads(SearchItem item, string q) => item.Matched == "group" && Of(q).Count > 0;

    /// <summary>The place of an item by its group in the everyday name's list, after them all when it is not in it, the usual service of each first.</summary>
    internal static int Rank(SearchItem item, string q)
    {
        var groups = Of(q);
        var at = groups.Index().FirstOrDefault(g => item.MedicareGroup?.Contains(g.Item, StringComparison.OrdinalIgnoreCase) == true, (Index: groups.Count, Item: string.Empty));
        var usual = Name(q) is { } name && FirstByName.GetValueOrDefault(name) is { } first && item.Descriptions.Any(d => first.IsMatch(d.Text));
        return (2 * at.Index) + (usual ? 0 : 1);
    }

    // Read by PostgreSQL too, so only what both kinds of regular expression write alike.
    private static Regex Usual(string about) => new(about, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>
    /// The words to look for in the groups' names: the groups an everyday name means, else the search itself. A slash is
    /// read as a space, as in their search words, so "MRI/MRA - Spine" is found.
    /// </summary>
    internal static string Asked(string q) =>
        (Of(q) is { Count: > 0 } groups ? string.Join(" or ", groups.Select(g => $"\"{g}\"")) : q).Replace('/', ' ');

    // The same words in any order, whatever the case, the punctuation and a plural s: "E&M code", "evaluation and
    // management" and "Office visits" are listed names.
    private static string Key(string text) => string.Join(' ', Tokens(text).Order(StringComparer.Ordinal));

    private static List<string> Tokens(string text) =>
        [.. Word().Matches(EvaluationAndManagement().Replace(text.ToLowerInvariant(), " em "))
            .Select(m => m.Value.Length > 3 && m.Value.EndsWith('s') && !m.Value.EndsWith("ss", StringComparison.Ordinal) ? m.Value[..^1] : m.Value)
            .Where(w => w is not ("a" or "an" or "and" or "code" or "for" or "of" or "s" or "service" or "the"))
            .Distinct()];

    [GeneratedRegex(@"\be\s*(/|&|\+|and)\s*m\b")]
    private static partial Regex EvaluationAndManagement();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
}
