### Makale Taslağı (Bölüm 1 + Bölüm 2)

**Başlık:**  
**Aggregate Root’ları Actor’a Dönüştürmek: DDD ile Actor Model’in Platform Seviyesinde Sentezi**

---

### 1. Giriş

Domain-Driven Design (DDD), karmaşık iş yazılımlarında domain bilgisini merkeze koyan ve yazılımın yapısını iş kurallarına göre şekillendiren güçlü bir yaklaşımdır. Özellikle **Aggregate** ve **Aggregate Root** kavramları, DDD’nin en önemli taktiksel araçlarından biridir. Aggregate, belirli iş kurallarının (invariant’ların) birlikte korunması gereken bir **consistency boundary** oluşturur. Aggregate Root ise bu sınırın dış dünyaya açılan tek giriş noktasıdır.

Ancak klasik DDD uygulamalarında Aggregate Root’ların **çalışma zamanı (runtime)** davranışı genellikle yeterince tanımlanmaz. Bir Aggregate Root, repository üzerinden yüklenir, Application Service veya Command Handler tarafından iş kuralları uygulanır ve transaction sonunda persistence katmanına kaydedilir. Bu model, domain davranışlarını ifade etmek açısından yeterli olsa da, **eşzamanlılık (concurrency)**, **sahiplik (ownership)**, **komut sıralaması** ve **dağıtık ortamlarda tutarlılık** gibi konularda her bounded context tarafından yeniden çözülmesi gereken problemler yaratır.

Son yıllarda Actor Model ve Virtual Actor paradigmalarının (Akka, Orleans, Dapr vb.) yükselişiyle birlikte, DDD topluluğunda Aggregate Root’ların Actor olarak modellenmesi fikri tekrar gündeme gelmiştir. Vaughn Vernon gibi önde gelen DDD uzmanları, Actor Model’in DDD ile doğal bir uyum içinde olduğunu belirtmektedir. Bu makalede, Aggregate Root’ların yalnızca “Actor gibi” değil, **programlama ortamı tarafından örtük (implicit) olarak Actor/Mailbox semantiğiyle çalıştırılması** gerektiğini savunan daha katı bir yaklaşımı tartışacağız.

Bu yaklaşım, klasik DDD’nin Aggregate modelini Actor modeliyle platform seviyesinde sentezleyerek, consistency, concurrency, ownership ve messaging sınırlarını aynı birim (Aggregate Root) üzerinde hizalamayı hedefler.

---

### 2. Klasik DDD’de Aggregate Root ve Concurrency Sorunları

Klasik DDD uygulamalarında Aggregate Root’lar genellikle şu akışla işlenir:

```
Application Handler
    ↓
Repository.Get(aggregateId)
    ↓
aggregate.DoSomething()
    ↓
unitOfWork.SaveChanges()
```

Bu modelin en büyük eksikliği, **Aggregate Root’un çalışma zamanı davranışının** tanımlanmamış olmasıdır. Özellikle aşağıdaki konular her proje veya bounded context tarafından yeniden ele alınmak zorunda kalınır:

- **Eşzamanlı Aggregate erişimi**: Aynı Aggregate’e iki farklı thread veya istek aynı anda eriştiğinde ne olur?
- **Command sıralaması**: Birden fazla komut geldiğinde hangi sıra ile işlenmelidir?
- **Aggregate state’inin tek sahipliği**: State’i kim, ne zaman ve nasıl değiştirebilir?
- **Optimistic concurrency**: Version kontrolü nasıl yapılmalı ve conflict’ler nasıl çözülmeli?
- **Idempotency**: Aynı komut tekrar geldiğinde ne yapılmalı?
- **Distributed ownership**: Aggregate farklı node’larda çalışırken sahiplik nasıl yönetilmeli?
- **Domain eventlerin güvenilir yayımlanması**: Transaction içinde event’ler nasıl güvenli şekilde dışarı çıkarılmalı?
- **Aggregate activation ve passivation**: Bellekte uzun süre tutulmayan Aggregate’ler nasıl yönetilmeli?

Bu soruların her biri, klasik modelde genellikle **tekrar eden altyapı kodu** veya **framework bağımlılıkları** ile çözülmeye çalışılır. Ancak bu çözümler, domain modelinin saflığını bozabilir ve bounded context’ler arasında tutarsız yaklaşımlara yol açabilir.

Özellikle yüksek eşzamanlılık gerektiren domain’lerde (sipariş sistemleri, sınav platformları, rezervasyon sistemleri, finansal işlemler vb.) bu problemler daha da belirgin hale gelir. Aynı Aggregate üzerinde çalışan birden fazla istek, iş kurallarının ihlal edilmesine veya veri tutarsızlıklarına neden olabilir.

Bu noktada ortaya çıkan soru şudur:  
**Aggregate Root’un kendisi, bu problemleri doğal olarak çözebilecek bir çalışma zamanı modeline sahip olabilir mi?**

Bir sonraki bölümde bu soruya verdiğimiz cevabı ve önerdiğimiz modeli inceleyeceğiz.

**Devam ediyorum.**

---

### 3. Çözüm: Aggregate Root’lara Örtük Actor Semantiği

Bu makalede önerdiğimiz yaklaşım, Aggregate Root’ların **sadece “Actor gibi”** davranması değil, **programlama ortamı tarafından örtük (implicit) olarak Actor/Mailbox semantiğiyle çalıştırılması**dır.

Temel eşitlikler şu şekildedir:

| Aggregate Kavramı          | Actor Model Karşılığı          |
|---------------------------|--------------------------------|
| Aggregate Root            | Actor Identity                 |
| Aggregate Object Graph    | Actor State                    |
| Aggregate Command         | Actor Message                  |
| Domain Event              | Actor Output                   |
| AggregateId               | Actor Address                  |

Bu modelde Aggregate Root, dışarıdan **doğrudan metot çağrısı** ile değil, **mailbox’a gönderilen komutlar** aracılığıyla değiştirilir. Dış dünya Aggregate Root’un mutable referansına sahip olamaz. Bunun yerine, Aggregate Root’un adresine (Aggregate Address) komut gönderilir ve runtime bu komutu ilgili Aggregate Actor’a yönlendirir.

Bu yaklaşımın en önemli özelliği şudur:  
**Actor/Mailbox semantiği, Aggregate sınıfının içine teknik altyapı olarak eklenmez.** Aggregate Root:

- Herhangi bir actor framework’ünden kalıtım almaz,
- `Channel<T>` veya benzeri bir mailbox taşımaz,
- Thread veya Task oluşturmaz,
- Broker veya DbContext bilmez.

Tüm bu sorumluluklar **programlama ortamının runtime katmanı** tarafından sağlanır. Domain modeli ise yalnızca iş kurallarına odaklanır.

Bu sayede Aggregate Root, klasik bir pasif domain nesnesi olmaktan çıkıp, **küçük bir aktif işlemci** gibi davranır. State’ine erişen her işlem, tek bir inbox ve tek bir serialized execution context üzerinden gerçekleşir. Bu da monitor/lock tabanlı klasik eşzamanlılık modeline kıyasla daha öngörülebilir ve güvenli bir yapı sağlar.

### 4. Temel Aksiyomlar

Bu modelin sağlam bir temele oturması için aşağıdaki aksiyomlar kabul edilmiştir:

**Aksiyom 1 — Tek Sahiplik**  
Her Aggregate state’inin tek mantıksal sahibi kendi Actor’üdür. Aggregate Root ve altındaki Entity ile Value Object’lerden oluşan object graph, aynı actor state’inin parçasıdır. State, başka bir thread, request veya Aggregate tarafından doğrudan değiştirilemez.

**Aksiyom 2 — Tek Giriş Noktası**  
Aggregate state’ini değiştiren tüm işlemler, mailbox’a gönderilen bir komut ile başlar. Dış dünya, Aggregate instance’ını mutable bir nesne referansı olarak elde edemez. Bunun yerine `orderActor.SendAsync(orderId, new ConfirmOrder())` gibi bir mekanizma kullanılır.

**Aksiyom 3 — Sıralı İşleme**  
Bir Aggregate aynı anda yalnızca bir komut işler. Aynı Aggregate kimliğine ait iki komut paralel olarak domain state’ini değiştiremez. Farklı Aggregate Actor’ler ise paralel çalışabilir.

**Aksiyom 4 — Senkron ve Kapsüllenmiş İç Dünya**  
Aggregate içindeki Entity ve Value Object çağrıları normal, senkron metot çağrıları olarak gerçekleştirilir. Ancak bu nesneler yalnızca Aggregate Root tarafından değiştirilebilir. Dışarıdan child Entity referansı üzerinden mutation yapılamaz. Child Entity’lerin mutation metotları `internal` olarak işaretlenmeli ve yalnızca Aggregate Root içinden çağrılmalıdır.

**Aksiyom 5 — Kimlikle Referans**  
Bir Aggregate, başka bir Aggregate’in nesne referansını taşımaz. İlişkiler Aggregate kimliği, Actor reference veya domain event aracılığıyla kurulur.

**Aksiyom 6 — Atomik Mesaj**  
Bir komutun başarılı şekilde işlenmesi sırasında Aggregate state değişikliği, version değişikliği, domain eventlerin Outbox kayıtları ve Processed Message kaydı aynı transaction içinde kaydedilir.

**Aksiyom 7 — At-least-once ve Idempotency**  
Programlama ortamı mesajların tekrar teslim edilebileceğini varsayar. Her komut benzersiz bir `MessageId` taşır. Aynı `MessageId` tekrar geldiğinde state tekrar değiştirilmez ve önceki sonuç döndürülür.

**Aksiyom 8 — Virtual Lifecycle**  
Her Aggregate Root mantıksal olarak bir Actor’dur; ancak her Aggregate sürekli aktif bir fiziksel actor değildir. Runtime, idle durumda olan Aggregate’leri passivate edebilir ve gerektiğinde tekrar aktive edebilir.

**Aksiyom 9 — Dış I/O Yok**  
Aggregate komut transaction’ı içinde uzak veya güvenilmez dış I/O çağrısı yapılmaz. Dış etkiler (e-posta gönderme, ödeme entegrasyonu vb.) Transactional Outbox sonrasında gerçekleştirilir.

**Aksiyom 10 — Query Ayrımı**  
Normal sorgular Aggregate Actor üzerinden yapılmaz. Write model Aggregate Actor’ler üzerinden, read model ise projection’lar üzerinden gerçekleştirilir.

Bu aksiyomlar, Aggregate Root’un hem **consistency boundary** hem de **concurrency boundary** olmasını aynı anda sağlar.

**Devam ediyorum.**

---

### 5. Gerçek Hayat Uygulaması: Sınav Çözme Sistemi (ExamAttempt)

Bu bölümde, önerilen modeli somut bir domain problemi üzerinden inceleyeceğiz: **Sınav Çözme (Exam Taking)** sistemi.

Bir adayın bir teste başladığı andan itibaren oluşturulan her **ExamAttempt** (test denemesi), sistemin en kritik ve en yüksek eşzamanlılık gerektiren Aggregate’lerinden biridir. Bu domain, Aggregate Root’ların Actor olarak modellenmesi için oldukça uygun bir örnektir.

#### 5.1 Neden ExamAttempt Bir Actor Olmalı?

Bir test denemesi sırasında korunması gereken iş kuralları (invariant’lar) şunlardır:

- Test yalnızca bir defa başlatılabilir.
- Test başlamadan cevap verilemez.
- Denemede bulunmayan bir soru cevaplanamaz.
- Soruda bulunmayan bir seçenek seçilemez.
- Süre bittikten sonra cevap değiştirilemez.
- Gönderilmiş (Submitted) bir test tekrar değiştirilemez.
- Puan, denemenin başladığı andaki sabit soru snapshot’ına göre hesaplanır.
- Aynı komut tekrar geldiğinde (idempotency) cevap ikinci kez uygulanmaz.
- Birden fazla cihaz veya tarayıcı sekmesi aynı denemeyi eşzamanlı olarak bozamaz.

Bu kuralların tamamı **tek bir consistency ve concurrency sınırı** içinde korunmalıdır. Bu sınırın sahibi **ExamAttempt** Aggregate Root’udur.

Klasik DDD modelinde bu kurallar genellikle Application Service’te veya Command Handler’da korunmaya çalışılır. Ancak bu yaklaşım, eşzamanlı erişim durumunda race condition ve veri tutarsızlığı riskini artırır. Actor modeli ise bu riski **mailbox + serialized execution** sayesinde doğal olarak ortadan kaldırır.

#### 5.2 ExamAttempt Aggregate Root Tasarımı

Her başlatılan test denemesi, kendi kimliğine sahip bağımsız bir **ExamAttempt Actor** olarak modellenir:

```
ExamAttempt-1001 → Tufan’ın test oturumu
ExamAttempt-1002 → Başka bir adayın test oturumu
ExamAttempt-1003 → ...
```

Farklı denemeler paralel çalışabilirken, aynı denemeye ait tüm komutlar **sıralı** olarak işlenir.

**Temel State:**
- `CandidateId`
- `ExamFormSnapshotId`
- `StartedAtUtc`, `ExpiresAtUtc`
- `Status` (InProgress, Submitted, Expired, Cancelled)
- `AttemptQuestion[]` koleksiyonu
- `EarnedScore`, `MaximumScore`

#### 5.3 Child Entity: AttemptQuestion

`AttemptQuestion`, **bağımsız bir Actor değildir**. Sade bir domain Entity’sidir ve state değişikliği yalnızca `ExamAttempt` Aggregate Root üzerinden yapılır.

Dışarıdan şu tarz bir çağrı **yasaktır**:

```csharp
attempt.Questions.First().RecordAnswer(optionId); // Yanlış
```

Bunun yerine Aggregate Root üzerinden şu şekilde çağrılır:

```csharp
attempt.Handle(new RecordAnswer(questionId, optionId));
```

`AttemptQuestion` sınıfında mutation metotları (`RecordAnswer`, `ClearAnswer`, `SetFlag`) `internal` olarak işaretlenir. Bu sayede kapsülleme (encapsulation) sağlanır ve mimari testlerle de kontrol edilebilir.

#### 5.4 ExamFormSnapshot Kullanımı

Test çözme sırasında test yöneticisi soru veya puan değiştirebileceği için, **canlı `ExamDefinition`** nesnesine bağımlı olmak tehlikelidir.

Bu nedenle test başladığında değişmez bir **ExamFormSnapshot** üretilir. Bu snapshot şunları içerir:

- Soru sırası ve içerikleri
- Seçenekler ve doğru cevap anahtarı
- Her sorunun puanı
- Test süresi ve geçme kuralları

Adayın test oturumu başladıktan sonra snapshot **değişmez**. Böylece canlı test tanımı değişse bile başlatılmış denemeler etkilenmez. Doğru cevaplar ve puanlama bilgileri yalnızca server-side write model içinde bulunur; client’a veya read model’e yansıtılmaz.

#### 5.5 Command Protokolü ve State Machine

ExamAttempt’in kabul ettiği başlıca komutlar:

- `StartExamAttempt`
- `RecordAnswer`
- `ClearAnswer`
- `SetQuestionFlag`
- `SubmitExamAttempt`
- `ExpireExamAttempt`

**State Machine:**

```
Actor henüz yok
      │
      ▼ StartExamAttempt
  InProgress
      │
      ├── RecordAnswer / ClearAnswer / SetQuestionFlag
      │
      ├── SubmitExamAttempt ──────► Submitted
      │
      └── ExpireExamAttempt ──────► Expired
```

Terminal durumlara (Submitted, Expired, Cancelled) geçen bir deneme tekrar `InProgress` olamaz.

#### 5.6 Zaman Yönetimi ve Reminder

Süreli testlerde zaman kontrolü kritik önemdedir. Client’ın gönderdiği zaman damgası manipüle edilebileceği için, **server/runtime** tarafından güvenilir `AcceptedAtUtc` değeri üretilir.

Test başladığında runtime, `ExpiresAtUtc` zamanında tetiklenecek bir **durable reminder** oluşturur. Bu reminder, süresi dolan denemeyi otomatik olarak `ExpireExamAttempt` komutu ile işler. Reminder da aynı Aggregate Actor adresine gittiği için, cevap komutlarıyla aynı serialized execution sınırında çalışır.

#### 5.7 Idempotency ve MessageId

Her komut benzersiz bir `MessageId` taşır. Aynı `MessageId` ile tekrar gelen bir `RecordAnswer` komutu ikinci kez uygulanmaz. Bu sayede network timeout, client retry veya birden fazla sekme gibi durumlarda veri tutarsızlığı önlenir.

#### 5.8 Read Model Ayrımı

Normal sorgular (test ilerlemesi, kalan süre, işaretlenen sorular vb.) doğrudan Actor mailbox’a gönderilmez. Bunun yerine **CQRS Read Model** (projection) üzerinden okunur. Actor yalnızca write (command) tarafında sorumludur.

Bu ayrım, Actor’ün yükünü azaltırken, UI’nın hızlı ve tutarlı okuma yapmasını sağlar.

**Devam ediyorum.**

---

### 6. Literatür ve Endüstri Desteği

Aggregate Root’ların Actor olarak modellenmesi fikri, son yıllarda hem akademik hem de endüstriyel literatürde giderek daha fazla yer bulmaktadır.

Vaughn Vernon, InfoQ’da yayınladığı makalesinde Actor Model ile DDD’nin güçlü bir uyum içinde olduğunu şu şekilde ifade etmektedir:

> “Actor model and Domain-Driven Design: The Actor model is well-suited for DDD; with messages representing concepts in the ubiquitous language and using aggregates as actors, a message can directly be sent to the aggregate where business rules are applied and entities persisted.”

Bu ifade, bizim önerdiğimiz modelin temel dayanaklarından biridir. Vernon, Aggregate’leri Actor olarak kullanmanın, mesajların ubiquitous language ile doğrudan eşleşmesini sağladığını ve iş kurallarının uygulanmasını kolaylaştırdığını vurgulamaktadır.

Stack Overflow ve çeşitli mimari tartışmalarında da benzer görüşler öne çıkmaktadır. Birçok geliştirici, Aggregate’in **consistency boundary** olması ile Actor’ün **concurrency ve ownership boundary** olması arasındaki doğal uyumu fark etmiştir. Özellikle “Aggregate’in iç state’ine yalnızca Actor üzerinden erişilmesi” ilkesi, hem DDD’nin kapsülleme anlayışıyla hem de Actor modelinin isolation garantisiyle örtüşmektedir.

Endüstriyel platformlarda da bu yaklaşım desteklenmektedir:

- **Akka Cluster Sharding**: Actor’lerin DDD Aggregate Root’larını temsil edebileceğini ve cluster ortamında dağıtık olarak çalıştırılabileceğini açıkça destekler.
- **Microsoft Orleans**: Virtual Actor (Grain) modeli, identity-based addressing, lazy activation, passivation ve serialized execution gibi özellikleri ile Aggregate Actor modeline çok yakın bir çalışma zamanı sunar.
- **Dapr**: Virtual Actor abstraction’ı ile benzer yetenekleri lightweight bir şekilde sağlar.

Bu platformlar, “Aggregate Root = Actor” yaklaşımının yalnızca teorik bir fikir değil, üretim ortamlarında başarıyla kullanılan bir desen olduğunu göstermektedir.

Ancak burada önemli bir ayrım yapmak gerekir. Literatürde ve mevcut platformlarda genellikle **“Aggregate Root’ları Actor olarak modelleyebilirsiniz”** yaklaşımı önerilmektedir. Bizim önerdiğimiz model ise bundan daha ileriye giderek, **“her Aggregate Root’un programlama ortamı tarafından örtük olarak Actor/Mailbox semantiğiyle çalıştırılması”** gerektiğini savunmaktadır. Bu, daha katı ve platform seviyesinde bir sentezdir.

### 7. Bu Yaklaşımın Sınırları ve Katkımız

Bu bölüm, makalenin en kritik kısmıdır. Çünkü burada hem yaklaşımın güçlü yönlerini hem de sınırlarını dürüstçe ortaya koymamız gerekmektedir.

**Aggregate-as-Actor yaklaşımı** literatürde ve üretim platformlarında bilinen, kabul gören bir desendir. Vaughn Vernon’un da belirttiği gibi, Aggregate Root’ları Actor olarak modellemek mümkündür ve birçok avantaja sahiptir. Akka, Orleans ve Dapr gibi platformlar bu deseni desteklemektedir.

Bununla birlikte, **“her Aggregate Root programlama ortamı tarafından örtük olarak bir Actor/Mailbox şeklinde çalıştırılmalıdır”** ilkesi, klasik DDD literatüründe yerleşik bir standart değildir. Bu yaklaşım, DDD’nin Aggregate modeliyle Actor ve Virtual Actor paradigmalarının daha katı ve sistematik bir sentezini temsil etmektedir.

Kısaca ifade etmek gerekirse:

> **Aggregate-as-Actor bilinen bir yaklaşım;**  
> **Implicit actor semantics for every Aggregate Root ise bizim daha katı sentezimizdir.**

Bu ayrım önemlidir. Bizim önerdiğimiz modelde Actor semantiği, domain sınıfına sonradan eklenen bir teknik özellik değil, **programlama ortamının Aggregate Root’a sağladığı yerleşik bir yürütme garantisi** olarak kabul edilmektedir. Bu garanti; tek sahiplik, sıralı komut işleme, virtual lifecycle, idempotency ve transactional outbox gibi özellikleri içerir.

#### Bu Yaklaşım Ne Zaman Uygundur?

Bu modelin güçlü olduğu durumlar şunlardır:

- Yüksek eşzamanlılık ve strict ordering gerektiren domain’ler (sınav sistemleri, rezervasyon, finansal işlemler, iş akışları)
- Aynı Aggregate üzerinde çalışan komutların iş sırasının iş kuralları açısından kritik olduğu senaryolar
- Dağıtık ortama geçişin planlandığı ve uzun vadede scalability ihtiyacı olan sistemler
- Idempotency ve reliable event publishing’in önemli olduğu event-driven mimariler

#### Bu Yaklaşım Ne Zaman Aşırı Olabilir?

Bazı durumlarda ise bu model aşırı veya gereksiz karmaşıklık yaratabilir:

- Çok basit CRUD ağırlıklı bounded context’lerde
- Komutların sıralamasının iş açısından kritik olmadığı durumlarda
- Ekip henüz message-driven programlama modeline hakim değilse
- Kısa vadede hızlı teslimatın öncelikli olduğu projelerde

Bu nedenle yaklaşım **opt-in** olarak başlatılmalı ve belirli Aggregate Root’lar üzerinde kademeli olarak uygulanmalıdır. Her Aggregate Root’u zorla Actor yapmak, basit use case’lerde de ortak command pipeline’dan geçmeye zorlamak anlamına gelir ki bu da gereksiz yük yaratabilir.

Sonuç olarak, bu modelin değeri **her durumda** değil, **doğru domain problemlerinde** ortaya çıkar. ExamAttempt gibi senaryolar bu değere iyi bir örnektir; çünkü burada consistency, concurrency ve ownership sınırlarının aynı birimde birleşmesi gerçek iş değeri üretmektedir.

**Devam ediyorum.**

---

### 8. Avantajlar, Trade-off’lar ve Riskler

Bu yaklaşımın getirdiği avantajlar ve olası dezavantajları dengeli bir şekilde değerlendirmek önemlidir.

#### Avantajlar

- **Consistency ve Concurrency Sınırlarının Birleşmesi**  
  Aynı Aggregate Root hem iş kurallarının (invariant) koruyucusu hem de eşzamanlı erişimin denetleyicisi olur. Bu, klasik DDD’de sık karşılaşılan “consistency ile concurrency’nin farklı yerlerde yönetilmesi” sorununu büyük ölçüde ortadan kaldırır.

- **Tek Sahiplik ve İzolasyon**  
  Her Aggregate Root’un state’ine yalnızca kendi mailbox’ı üzerinden erişilmesi, thread-safety ve race condition riskini doğal olarak azaltır. Child Entity’lerin ayrı thread-safety mekanizmasına ihtiyacı kalmaz.

- **Command Sıralamasının Standartlaşması**  
  Aynı Aggregate kimliğine ait komutlar otomatik olarak sıralı işlenir. Bu, özellikle sınav, sipariş, rezervasyon gibi domain’lerde iş kuralları açısından kritik bir kazanımdır.

- **Idempotency’nin Platform Özelliği Haline Gelmesi**  
  `MessageId` tabanlı idempotency, her Aggregate için standart hale gelir. Retry, duplicate delivery ve network timeout gibi durumlar daha güvenli yönetilir.

- **Distributed Deployment ile Domain Modelinin Ayrışmaması**  
  Dağıtık ortama geçildiğinde domain modeli büyük ölçüde aynı kalır. Sadece runtime katmanı (activation, partitioning, routing) değişir.

- **Virtual Lifecycle ile Kaynak Verimliliği**  
  Idle durumda olan Aggregate’ler passivate edilebilir. Bu, özellikle binlerce aktif ExamAttempt gibi senaryolarda bellek ve kaynak kullanımını optimize eder.

#### Trade-off’lar ve Riskler

- **Basit Use Case’lerde Ek Yük**  
  Çok basit CRUD ağırlıklı Aggregate’ler de ortak command pipeline’dan geçmek zorunda kalabilir. Bu, bazı durumlarda gereksiz karmaşıklık yaratır.

- **Command ve Event Sınıflarının Artması**  
  Her state değişikliği için command ve event tanımlamak gerekir. Bu, başlangıçta daha fazla kod yazımına neden olur.

- **Actor Runtime Kritik Bir Bileşen Haline Gelir**  
  Sistem, Actor runtime’ın (activation, passivation, mailbox, partitioning, recovery) doğru çalışmasına bağımlı hale gelir. Bu runtime’da oluşacak bir sorun tüm sistemi etkileyebilir.

- **Debugging Zorluğu**  
  Doğrudan metot çağrısı modeline kıyasla debugging daha karmaşık olabilir. Hata takibi mailbox, command ve event akışı üzerinden yapılmak zorunda kalır.

- **Hot Aggregate Riski**  
  Bir Aggregate’e gelen mesaj hızı, işleme hızını sürekli olarak aşarsa “Hot Aggregate” oluşur. Bu durumda mailbox derinliği artar ve sistem yavaşlar. Bu risk, özellikle yanlış Aggregate sınırları çizildiğinde ortaya çıkar.

- **Ekip Öğrenme Eğrisi**  
  Ekip üyelerinin message-driven programlama modeline, Actor kavramlarına ve yeni çalışma paradigmalarına hakim olması gerekir. Bu, özellikle klasik DDD’ye alışkın ekipler için zaman alabilir.

Bu trade-off’lar, yaklaşımın her durumda “en iyi çözüm” olmadığını gösterir. Değer, **doğru domain problemlerinde** ve **doğru migration stratejisiyle** ortaya çıkar.

### 9. Uygulama ve Migration Stratejisi

Bu modeli sıfırdan tüm sisteme uygulamak riskli olabilir. Bunun yerine **kademeli (incremental)** bir geçiş öneriyoruz.

#### Aşama 1 — Opt-in

Yalnızca seçilen Aggregate Root’lar Active Aggregate (Actor) olarak çalıştırılır. Seçim kriterleri şunlar olabilir:

- Yüksek concurrency conflict riski
- Command sıralamasının iş açısından kritik olması
- Uzun süreli state machine davranışı
- Yüksek idempotency ihtiyacı
- Dağıtık komut kabulü

Bu aşamada runtime, sınırlı bir bounded context veya belirli Aggregate’ler üzerinde doğrulanır. Diğer Aggregate’ler klasik repository + handler modeli ile çalışmaya devam eder.

#### Aşama 2 — Hybrid

Tüm Aggregate command’leri ortak bir `AggregateCommandDispatcher` üzerinden geçirilir. Dispatcher, bazı Aggregate’leri doğrudan çalıştırırken, bazılarını Actor/Mailbox üzerinden çalıştırabilir. Application katmanı bu ayrımı bilmez.

Bu aşamada standartlaştırılması gereken konular şunlardır:

- Command envelope ve `MessageId`
- `ExpectedVersion` politikası
- Transaction ve Outbox yönetimi
- Domain event toplama
- Observability (tracing, metrics)

#### Aşama 3 — Full

Tüm Aggregate Root’lar mantıksal Actor/Mailbox semantiğiyle çalıştırılır. Basit Aggregate’ler fiziksel olarak direct executor veya kısa ömürlü actor execution kullanabilirken, programlama modeli yine Actor/Mailbox olarak kalır. Dağıtık ihtiyaç duyan Aggregate’ler ise durable broker + partitioning ile desteklenir.

Bu aşamada klasik repository kullanımı yalnızca Actor Runtime içinden izin verilir.

#### .NET’te Başlangıç Seçenekleri

Şu anda .NET ekosisteminde iki ana yol vardır:

1. **Custom Lightweight Runtime** (Önerilen başlangıç)  
   Kendi `ActiveAggregateRoot` base class’ınızı oluşturarak, `Channel<T>` tabanlı mailbox ve basit bir dispatcher ile başlayabilirsiniz. Bu yol, framework bağımlılığını minimize eder ve öğrenme eğrisini düşürür.

2. **Microsoft Orleans**  
   Virtual Actor (Grain) modelini doğrudan kullanabilirsiniz. Grain’leri Aggregate Root olarak modellemek, activation/passivation, reminders ve cluster dağıtımı gibi yetenekleri hazır olarak sağlar. Uzun vadede daha güçlü bir çözümdür.

Her iki yaklaşım da yukarıdaki aksiyomları destekleyebilir. Seçim, ekibin olgunluk seviyesine ve uzun vadeli hedeflere göre yapılmalıdır.

**Devam ediyorum.**

---

### 10. Sonuç

Bu makalede, Domain-Driven Design’daki Aggregate Root kavramını Actor Model ile platform seviyesinde sentezleyen bir yaklaşımı inceledik.

Klasik DDD’de Aggregate Root’lar genellikle pasif domain nesneleri olarak modellenir. İş kuralları domain sınıflarında tanımlanırken, eşzamanlılık, sahiplik, command sıralaması ve distributed ownership gibi konular genellikle uygulama katmanında veya altyapı kodunda çözülmeye çalışılır. Bu durum, özellikle yüksek eşzamanlılık gerektiren domain’lerde tekrar eden problemler ve tutarsız çözümler üretir.

Önerdiğimiz modelde ise her Aggregate Root, programlama ortamı tarafından **örtük olarak bir Actor/Mailbox** şeklinde çalıştırılır. Bu yaklaşım şu temel eşitliklere dayanır:

- Aggregate Root = Actor Identity
- Aggregate Command = Actor Message
- Domain Event = Actor Output
- Aggregate Object Graph = Actor State

Bu model, consistency boundary ile concurrency boundary’yi aynı birim üzerinde birleştirir. Tek sahiplik, sıralı komut işleme, idempotency, virtual lifecycle ve transactional outbox gibi özellikler, Aggregate Root’un doğal çalışma zamanı garantileri haline gelir.

ExamAttempt örneği, bu yaklaşımın gerçek hayattaki bir uygulaması olarak incelenmiştir. Sınav çözme gibi yüksek eşzamanlılık, strict ordering ve idempotency gerektiren bir domainde, her test denemesinin bağımsız bir Actor olarak modellenmesi, iş kurallarının korunmasını ve sistemin ölçeklenebilirliğini önemli ölçüde kolaylaştırmaktadır.

Literatürde ve endüstriyel platformlarda (Vaughn Vernon, Akka, Orleans, Dapr) Aggregate Root’ların Actor olarak modellenmesi bilinen ve desteklenen bir yaklaşımdır. Ancak bizim önerdiğimiz model, bundan daha ileriye giderek **her Aggregate Root’a örtük actor semantics** sağlayan daha katı bir platform sentezini temsil etmektedir. Bu ayrım, hem yaklaşımın dayanaklarını netleştirmekte hem de iddianın sınırlarını korumaktadır.

Bu modelin değeri, her durumda değil, **doğru domain problemlerinde** ortaya çıkar. Yüksek concurrency, command sıralamasının kritik olduğu ve uzun vadede dağıtık ortama geçişin planlandığı sistemlerde güçlü faydalar sağlar. Bununla birlikte, basit CRUD ağırlıklı bounded context’lerde veya ekibin message-driven paradigmaya henüz hakim olmadığı durumlarda aşırı karmaşıklık yaratabilir.

Sonuç olarak, Aggregate Root’ları Actor’a dönüştürmek yalnızca bir teknik tercih değil, **domain modelinin çalışma zamanı davranışını nasıl tanımladığımız** ile ilgili temel bir mimari karardır. Bu karar, hem yazılımın uzun vadeli evrimini hem de ekiplerin domain odaklı düşünme biçimini doğrudan etkilemektedir.

Gelecek çalışmalarda, bu modelin Orleans gibi virtual actor platformları üzerindeki uygulaması, hot aggregate tespiti ve otomatik mitigation stratejileri, ayrıca büyük ölçekli production deneyimlerinin paylaşılması planlanmaktadır.





